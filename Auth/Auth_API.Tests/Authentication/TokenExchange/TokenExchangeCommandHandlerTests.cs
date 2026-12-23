using System.Text.Json;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Authentication.TokenExchange;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Access;
using Auth.Domain.ValueObjects;
using Auth_API.Common.Authentication;
using Auth_API.Tests.Authentication.OidcUserInfo;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using AppEntity = Auth.Domain.Entities.Application;

namespace Auth_API.Tests.Authentication.TokenExchange;

/// <summary>
/// OI-293 Part 3 (P2b): the token-exchange grant, step by step. Real subject tokens from the real
/// token service, validated by the real <see cref="ApplicationAccessTokenValidator"/> over the
/// userinfo profile; the real revocation check over a stubbed revocation store; the issued token
/// minted by the same real service and decoded. The client authenticator and the repositories
/// are stubs. One test per refusal, each asserting its code and that nothing was issued.
/// </summary>
public sealed class TokenExchangeCommandHandlerTests : IDisposable
{
    private const string ActorCode = "MCP";
    private const string TargetCode = "CRM";
    private const string Assertion = "assertion.header.signature";

    /// <summary>The rate limit of the pair the fixture opens (OI-309): the limit a pair opens with.</summary>
    private const int PairLimit = ApplicationDelegationGrant.DefaultRequestsPerMinutePerPerson;

    private readonly UserInfoTokens _tokens = new();
    private readonly Mock<IClientAuthenticator> _authenticator = new();
    private readonly Mock<ITokenBlacklistService> _blacklist = new();
    private readonly Mock<IUserSessionRepository> _sessions = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IApplicationDelegationGrantRepository> _pairs = new();
    private readonly Mock<IDelegationConsentRepository> _consents = new();
    private readonly Mock<IApplicationAccessRepository> _access = new();
    private readonly Mock<IDefaultMemberRoleGranter> _defaultMemberRole = new();
    private readonly Mock<ITokenClaimsResolver> _claims = new();
    private readonly Mock<IPublisher> _publisher = new();
    private readonly CollectingLogger _log = new();
    private readonly IdentityProviderSettings _idp = new() { ApplicationMfaEnforcement = nameof(ApplicationMfaEnforcementMode.Enforce) };

    private readonly User _user = TestHelpers.CreateUser();
    private readonly AppEntity _actor = TestHelpers.CreateApplication(code: ActorCode);
    private readonly AppEntity _target = TestHelpers.CreateApplication(code: TargetCode);
    private readonly UserSession _session;
    private readonly List<TokenExchangedEvent> _published = [];
    private readonly List<CancellationToken> _publishTokens = [];

    public TokenExchangeCommandHandlerTests()
    {
        _session = TestHelpers.CreateUserSession(
            userId: _user.Id, applicationId: _actor.Id, methods: AuthenticationMethods.Password);
        _target.SetAllowedScopes(["openid", "profile"], Guid.NewGuid());

        _authenticator
            .Setup(a => a.AuthenticateAsync(It.IsAny<ClientAssertionRequest>(), MachineKeyPurpose.Delegation, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AuthenticatedClient(Guid.NewGuid(), "delegation-kid", _actor.Id, ActorCode, "jti-1", DateTime.UtcNow.AddMinutes(1)));
        _sessions.Setup(r => r.GetByIdAsync(_session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_session);
        _users.Setup(r => r.GetByIdAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_user);
        _applications.Setup(r => r.GetByCodeAsync(TargetCode, It.IsAny<CancellationToken>())).ReturnsAsync(_target);
        _applications.Setup(r => r.GetByCodeAsync(ActorCode, It.IsAny<CancellationToken>())).ReturnsAsync(_actor);
        _pairs.Setup(r => r.FindOpenPairAsync(_target.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync(OpenPair());
        // The person agreed on the consent page (OI-293 P5), through some program address of the actor.
        _consents.Setup(r => r.ExistsForAnyOriginAsync(_user.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _access.Setup(r => r.IsUserEntitledAsync(_user.Id, _target.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _claims.Setup(r => r.ResolveAsync(_user.Id, _target.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TokenClaims(["crm-agent"], ["crm:contacts:read"], [], null));
        _publisher
            .Setup(p => p.Publish(It.IsAny<TokenExchangedEvent>(), It.IsAny<CancellationToken>()))
            .Callback<TokenExchangedEvent, CancellationToken>((e, token) =>
            {
                _published.Add(e);
                _publishTokens.Add(token);
            })
            .Returns(Task.CompletedTask);
    }

    public void Dispose() => _tokens.Dispose();

    /// <summary>An open pair as step 11 reads it, with <paramref name="limit"/>.</summary>
    private static DelegationPairRow OpenPair(int? limit = PairLimit) => new() { RequestsPerMinutePerPerson = limit };

    private TokenExchangeCommandHandler Handler(JwtSettings? savedJwtSettings = null) => new(
        _authenticator.Object,
        new ApplicationAccessTokenValidator(_tokens.UserInfoParameters),
        new AccessTokenRevocationCheck(_blacklist.Object),
        _sessions.Object,
        _users.Object,
        _applications.Object,
        _pairs.Object,
        _consents.Object,
        _access.Object,
        _defaultMemberRole.Object,
        _claims.Object,
        _tokens.Service,
        _publisher.Object,
        TestHelpers.CreateOptions(_idp),
        TestHelpers.CreateOptions(savedJwtSettings ?? _tokens.Settings),
        TimeProvider.System,
        _log);

    /// <summary>The person's access token for the actor, as the code exchange mints it.</summary>
    private string SubjectToken(string audience = ActorCode, Guid? sessionId = null, string? scope = "openid profile email") =>
        _tokens.Service.GenerateAccessToken(
            _user, ["mcp:use"], ["mcp-user"], AccessTokenAuthentication.Unrecorded,
            sessionId: sessionId ?? _session.Id, audience: audience, scope: scope);

    /// <summary>A token an earlier exchange issued, for the actor this time: it names an actor in act.</summary>
    private string ExchangedSubjectToken() =>
        _tokens.Service.GenerateDelegatedAccessToken(
            _user, new TokenClaims(["mcp-user"], ["mcp:use"], [], null), _session.Id, ActorCode, "openid", "OTHER",
            DateTime.UtcNow.AddMinutes(5), requestsPerMinutePerPerson: null);

    /// <summary>A subject token of the actor with only <paramref name="left"/> to live.</summary>
    private string SubjectTokenEndingIn(TimeSpan left) =>
        _tokens.Custom(_user.Id, descriptor =>
        {
            descriptor.Audience = ActorCode;
            descriptor.Expires = DateTime.UtcNow.Add(left);
            descriptor.Claims["sid"] = _session.Id.ToString();
        });

    private static TokenExchangeCommand Command(
        string? subjectToken,
        string? subjectTokenType = TokenExchangeGrant.AccessTokenType,
        string? requestedTokenType = null,
        string? actorToken = null,
        string? actorTokenType = null,
        string? audience = TargetCode,
        bool audienceRepeated = false,
        string? resource = null,
        string? scope = null) =>
        new(ClientAuthenticator.JwtBearerAssertionType, Assertion, null, subjectToken, subjectTokenType, requestedTokenType,
            actorToken, actorTokenType, audience, audienceRepeated, resource, scope, "203.0.113.7");

    private Task<ErrorOr<TokenExchangeResponse>> Exchange(TokenExchangeCommand command) =>
        Handler().Handle(command, CancellationToken.None);

    private Task<ErrorOr<TokenExchangeResponse>> Exchange(string? subjectToken = null) =>
        Exchange(Command(subjectToken ?? SubjectToken()));

    private void IssuedNothing(ErrorOr<TokenExchangeResponse> result, Error expected)
    {
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(expected.Code);
        _claims.Verify(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never,
            "a refusal resolves no authority");
        _published.Should().BeEmpty("a refusal issues nothing, so nothing is audited");
        _defaultMemberRole.Verify(g => g.GrantOnEntryAsync(It.IsAny<AppEntity>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "OI-293 P3: a refused entry gives no default role, whichever step refused it");
    }

    private static JsonElement Payload(string token)
    {
        var segment = token.Split('.')[1];
        return JsonDocument.Parse(Base64UrlEncoder.Decode(segment)).RootElement.Clone();
    }

    private static void Demand(AppEntity application, bool twoSteps = false, int? window = null) =>
        application.Update(
            application.Name, application.Description, application.BaseUrl, application.LogoUrl, application.LogoUrlDark,
            application.ContactEmail, application.AllowSelfRegistration, twoSteps, application.RequireEmailVerification,
            application.SessionTimeoutMinutes, application.MaxConcurrentSessions, application.AccessMode, Guid.NewGuid(), window);

    // ===== The token issued =====

    [Fact]
    public async Task Handle_WithAnOpenTargetAndALiveSession_IssuesATokenForTheTarget_ActingAsTheActor()
    {
        var subjectToken = SubjectToken();

        var result = await Exchange(subjectToken);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        var issued = result.Value;
        issued.IssuedTokenType.Should().Be(TokenExchangeGrant.AccessTokenType);
        issued.TokenType.Should().Be("Bearer");

        var payload = Payload(issued.AccessToken);
        payload.GetProperty("aud").GetString().Should().Be(TargetCode);
        payload.GetProperty("sub").GetString().Should().Be(_user.Id.ToString());
        payload.GetProperty("sid").GetString().Should().Be(_session.Id.ToString(), "the person's session in the actor stays the one session");
        var act = payload.GetProperty("act");
        act.ValueKind.Should().Be(JsonValueKind.Object, "RFC 8693 §4.1: act is a JSON object, never a string");
        act.EnumerateObject().Select(member => member.Name).Should().Equal("sub");
        act.GetProperty("sub").GetString().Should().Be(ActorCode);
        payload.GetProperty("jti").GetString().Should().NotBe(Payload(subjectToken).GetProperty("jti").GetString(), "a new jti");

        // The issued token is an application token the target's own checks accept.
        var validated = await UserInfoTokens.ValidateAsync(issued.AccessToken, _tokens.UserInfoParameters);
        validated.IsValid.Should().BeTrue(validated.Exception?.Message);
    }

    [Fact]
    public async Task Handle_WithAnOpenTarget_CarriesThePersonsOwnAuthorityInTheTarget()
    {
        var issued = (await Exchange()).Value;

        _claims.Verify(r => r.ResolveAsync(_user.Id, _target.Id, It.IsAny<CancellationToken>()), Times.Once,
            "the person's authority in the target, never in the actor");
        var payload = Payload(issued.AccessToken);
        payload.GetProperty("roles").GetString().Should().Be("crm-agent");
        payload.GetProperty("permissions").GetString().Should().Be("crm:contacts:read");
        payload.GetRawText().Should().NotContain("mcp:use", "nothing of the subject token's own authority rides along");
    }

    [Fact]
    public async Task Handle_WithAnOpenTarget_NarrowsTheSubjectTokensScopeToTheTargets()
    {
        var issued = (await Exchange(SubjectToken(scope: "openid profile email"))).Value;

        issued.Scope.Should().Be("openid profile", "email is not among the target's allowed scopes");
        Payload(issued.AccessToken).GetProperty("scope").GetString().Should().Be("openid profile");
    }

    [Fact]
    public async Task Handle_WithAnOpenTarget_LivesFiveMinutesAtMost()
    {
        var before = DateTimeOffset.UtcNow;

        var issued = (await Exchange()).Value;

        issued.ExpiresIn.Should().BeInRange(1, (int)TokenExchangeGrant.MaxTokenLifetime.TotalSeconds);
        var payload = Payload(issued.AccessToken);
        var exp = payload.GetProperty("exp").GetInt64();
        // Read from the token itself, not the wall clock: the expiry is fixed before the mint
        // takes iat, so this holds however slow the runner (REVIEW 194 F3). Without the cap it is
        // the configured fifteen minutes.
        (exp - payload.GetProperty("iat").GetInt64()).Should().BeLessThanOrEqualTo((long)TokenExchangeGrant.MaxTokenLifetime.TotalSeconds);
        DateTimeOffset.FromUnixTimeSeconds(exp).Should().BeAfter(before.AddMinutes(4), "the subject token has fifteen minutes left");
    }

    [Fact]
    public async Task Handle_WithASubjectTokenEndingSooner_IssuesATokenThatEndsNoLaterThanIt()
    {
        var subjectToken = SubjectTokenEndingIn(TimeSpan.FromSeconds(90));

        var result = await Exchange(subjectToken);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        var issued = result.Value;

        var subjectExpiry = Payload(subjectToken).GetProperty("exp").GetInt64();
        Payload(issued.AccessToken).GetProperty("exp").GetInt64().Should().BeLessThanOrEqualTo(subjectExpiry);
        issued.ExpiresIn.Should().BeLessThanOrEqualTo(90);
    }

    [Fact]
    public async Task Handle_WithAnOpenTarget_IssuesNoRefreshTokenAndWritesNoSession()
    {
        var issued = (await Exchange()).Value;

        JsonSerializer.SerializeToElement(issued).EnumerateObject().Select(member => member.Name)
            .Should().BeEquivalentTo("access_token", "issued_token_type", "token_type", "expires_in", "scope");
        _sessions.Verify(
            r => r.CreateWithFirstTokenAsync(
                It.IsAny<UserSession>(), It.IsAny<RefreshToken>(), It.IsAny<SignInPremise>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WithAnOpenTarget_PublishesTheExchange_WithNoCancellation()
    {
        await Exchange();

        var exchanged = _published.Should().ContainSingle().Subject;
        exchanged.UserId.Should().Be(_user.Id);
        exchanged.SessionId.Should().Be(_session.Id);
        exchanged.ActorApplicationId.Should().Be(_actor.Id);
        exchanged.ActorApplicationCode.Should().Be(ActorCode);
        exchanged.TargetApplicationId.Should().Be(_target.Id);
        exchanged.TargetApplicationCode.Should().Be(TargetCode);
        exchanged.IpAddress.Should().Be("203.0.113.7");
        _publishTokens.Should().Equal(CancellationToken.None);
    }

    [Fact]
    public async Task Handle_WithAnyOutcome_LogsNeitherTheSubjectTokenNorTheAssertionNorTheIssuedToken()
    {
        var subjectToken = SubjectToken();
        var issued = (await Exchange(subjectToken)).Value;
        await Exchange(Command(subjectToken, audience: "UNKNOWN"));
        await Exchange(Command(subjectToken, scope: "openid"));

        _log.Lines.Should().NotBeEmpty();
        _log.Lines.Should().NotContain(line => line.Contains(subjectToken) || line.Contains(Assertion) || line.Contains(issued.AccessToken));
        _log.Lines.Should().NotContain(line => line.Contains("UNKNOWN"), "the audience as sent is attacker-chosen text");
    }

    // ===== OI-309: the pair's rate limit rides in the issued token =====

    [Theory]
    [InlineData(PairLimit)]
    [InlineData(1)]
    [InlineData(100_000)]
    public async Task Handle_WithAPairThatHasARateLimit_TheTokenCarriesIt_AsATopLevelJsonNumber(int limit)
    {
        _pairs.Setup(r => r.FindOpenPairAsync(_target.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync(OpenPair(limit));

        var result = await Exchange();

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        var payload = Payload(result.Value.AccessToken);
        var claim = payload.GetProperty("delegated_requests_per_minute");
        claim.ValueKind.Should().Be(JsonValueKind.Number, "a JSON number, never a string");
        claim.GetRawText().Should().Be(limit.ToString(System.Globalization.CultureInfo.InvariantCulture), "an integer, as written");
        JwtClaimNames.DelegatedRequestsPerMinute.Should().Be("delegated_requests_per_minute");
        payload.GetProperty("act").EnumerateObject().Select(member => member.Name).Should().Equal(["sub"],
            "RFC 8693 §4.1 keeps act for the actor's identity; the limit is top-level");
        var validated = await UserInfoTokens.ValidateAsync(result.Value.AccessToken, _tokens.UserInfoParameters);
        validated.IsValid.Should().BeTrue("the target application reads nothing new and still accepts the token");
    }

    [Fact]
    public async Task Handle_WithAPairWithoutARateLimit_TheTokenHasNoClaim()
    {
        _pairs.Setup(r => r.FindOpenPairAsync(_target.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync(OpenPair(null));

        var result = await Exchange();

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        Payload(result.Value.AccessToken).TryGetProperty(JwtClaimNames.DelegatedRequestsPerMinute, out _)
            .Should().BeFalse("absent means no limit, never a null or a zero");
    }

    [Fact]
    public void ATokenNotFromTheExchange_NeverCarriesTheRateLimit()
    {
        // GenerateAccessToken has no way to write it: every sign-in, refresh and platform token.
        Payload(SubjectToken()).TryGetProperty(JwtClaimNames.DelegatedRequestsPerMinute, out _).Should().BeFalse();
        Payload(_tokens.Service.GenerateAccessToken(_user, ["p"], ["r"], AccessTokenAuthentication.Unrecorded))
            .TryGetProperty(JwtClaimNames.DelegatedRequestsPerMinute, out _).Should().BeFalse();
    }

    [Fact]
    public async Task Handle_Step11_ReadsThePairAndItsLimit_InOneRead_AndNeverAsksWhetherItExists()
    {
        var result = await Exchange();

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        _pairs.Verify(r => r.FindOpenPairAsync(_target.Id, _actor.Id, It.IsAny<CancellationToken>()), Times.Once);
        _pairs.Verify(r => r.ExistsAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "the opening and its limit come from one statement, not a check and a second read");
    }

    // ===== Step 2: the client =====

    [Fact]
    public async Task Handle_AuthenticatesTheClient_WithADelegationKeyOnly()
    {
        await Exchange();

        _authenticator.Verify(a => a.AuthenticateAsync(
            It.Is<ClientAssertionRequest>(r => r.Assertion == Assertion && r.IpAddress == "203.0.113.7"),
            MachineKeyPurpose.Delegation, It.IsAny<CancellationToken>()), Times.Once);
        _authenticator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_WhenTheClientDoesNotAuthenticate_IsInvalidClient_AndReadsNothingElse()
    {
        _authenticator
            .Setup(a => a.AuthenticateAsync(It.IsAny<ClientAssertionRequest>(), It.IsAny<MachineKeyPurpose>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AuthErrors.InvalidClient);

        IssuedNothing(await Exchange(), AuthErrors.InvalidClient);
        _sessions.VerifyNoOtherCalls();
        _users.VerifyNoOtherCalls();
        _applications.VerifyNoOtherCalls();
        _pairs.VerifyNoOtherCalls();
        _blacklist.VerifyNoOtherCalls();
    }

    // ===== Step 3: the form =====

    public static TheoryData<string, Func<string, TokenExchangeCommand>, string> Forms => new()
    {
        { "no subject_token", _ => Command(null), AuthErrors.TokenRequired.Code },
        { "an empty subject_token", _ => Command(""), AuthErrors.TokenRequired.Code },
        { "no subject_token_type", token => Command(token, subjectTokenType: null), AuthErrors.UnsupportedTokenType.Code },
        { "a refresh token type", token => Command(token, subjectTokenType: "urn:ietf:params:oauth:token-type:refresh_token"), AuthErrors.UnsupportedTokenType.Code },
        { "an id token requested", token => Command(token, requestedTokenType: "urn:ietf:params:oauth:token-type:id_token"), AuthErrors.UnsupportedTokenType.Code },
        { "an actor token", token => Command(token, actorToken: "another.token.here"), AuthErrors.UnsupportedTokenType.Code },
        { "an actor token type", token => Command(token, actorTokenType: TokenExchangeGrant.AccessTokenType), AuthErrors.UnsupportedTokenType.Code },
        { "no audience", token => Command(token, audience: null), AuthErrors.InvalidTarget.Code },
        { "an empty audience", token => Command(token, audience: ""), AuthErrors.InvalidTarget.Code },
        { "a repeated audience", token => Command(token, audienceRepeated: true), AuthErrors.InvalidTarget.Code },
        { "a resource", token => Command(token, resource: "https://crm.example.com/"), AuthErrors.InvalidTarget.Code },
        { "an empty resource", token => Command(token, resource: ""), AuthErrors.InvalidTarget.Code },
        { "a scope", token => Command(token, scope: "openid"), AuthErrors.InvalidScope.Code },
    };

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task Handle_WithAFormThisGrantDoesNotTake_IsRefusedWithItsCode(string form, Func<string, TokenExchangeCommand> command, string code)
    {
        var result = await Exchange(command(SubjectToken()));

        result.IsError.Should().BeTrue(form);
        result.FirstError.Code.Should().Be(code, form);
        _published.Should().BeEmpty();
        _sessions.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_WithTheAccessTokenTypeRequested_Issues()
    {
        var result = await Exchange(Command(SubjectToken(), requestedTokenType: TokenExchangeGrant.AccessTokenType));

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
    }

    // ===== Steps 4 to 9: the subject token =====

    [Theory]
    [InlineData("not-a-token")]
    [InlineData("a.b.c")]
    public async Task Handle_WithASubjectTokenThatDoesNotValidate_IsInvalidToken(string subjectToken) =>
        IssuedNothing(await Exchange(subjectToken), AuthErrors.InvalidToken);

    [Fact]
    public async Task Handle_WithAPlatformToken_IsInvalidToken() =>
        IssuedNothing(await Exchange(_tokens.ForPlatform(_user)), AuthErrors.InvalidToken);

    [Fact]
    public async Task Handle_WithAMachineToken_IsInvalidToken() =>
        // The actor's own machine token: no person behind it, and the machine audience.
        IssuedNothing(await Exchange(_tokens.Service.GenerateMachineAccessToken(ActorCode, ["apikeys.validate"])), AuthErrors.InvalidToken);

    [Fact]
    public async Task Handle_WithABackchannelLogoutToken_IsInvalidToken() =>
        // Signed by this server for the actor, naming the person and a live session of the actor:
        // only its type (logout+jwt) tells it from an access token.
        IssuedNothing(await Exchange(_tokens.Service.GenerateLogoutToken(ActorCode, _user.Id, _session.Id)), AuthErrors.InvalidToken);

    [Fact]
    public async Task Handle_WithASubjectTokenJustPastItsExpiry_IsInvalidToken_ThoughTheClockSkewAcceptsIt()
    {
        var subjectToken = _tokens.Custom(_user.Id, descriptor =>
        {
            descriptor.Audience = ActorCode;
            descriptor.IssuedAt = DateTime.UtcNow.AddMinutes(-10);
            descriptor.NotBefore = DateTime.UtcNow.AddMinutes(-10);
            descriptor.Expires = DateTime.UtcNow.AddSeconds(-10);
            descriptor.Claims["sid"] = _session.Id.ToString();
        });
        (await UserInfoTokens.ValidateAsync(subjectToken, _tokens.UserInfoParameters)).IsValid
            .Should().BeTrue("the validator's clock skew still accepts it: the grant's own check is what refuses it");

        IssuedNothing(await Exchange(subjectToken), AuthErrors.InvalidToken);
    }

    [Fact]
    public async Task Handle_WithASubjectTokenOfAnotherApplication_IsInvalidToken() =>
        // Plan §6 case 2: a token the person's sign-in gave another application is never the
        // actor's to exchange, whatever that application is.
        IssuedNothing(await Exchange(SubjectToken(audience: "SHOP")), AuthErrors.InvalidToken);

    [Fact]
    public async Task Handle_WithASubjectTokenOfTheTargetItself_IsInvalidToken() =>
        IssuedNothing(await Exchange(SubjectToken(audience: TargetCode)), AuthErrors.InvalidToken);

    [Fact]
    public async Task Handle_WithASubjectTokenOfTheActorInLowerCase_Issues()
    {
        // Codes compare as the server stores them, in upper case.
        var result = await Exchange(SubjectToken(audience: "mcp"));

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
    }

    [Fact]
    public async Task Handle_WithAnExchangedTokenAsTheSubject_IsInvalidToken() =>
        // Plan §6 case 8: no chain. A token issued by an exchange names its actor in act; this
        // one is the actor's, of a live session of the actor's, so only act refuses it.
        IssuedNothing(await Exchange(ExchangedSubjectToken()), AuthErrors.InvalidToken);

    [Fact]
    public async Task Handle_WithARevokedSubjectToken_IsInvalidToken()
    {
        _blacklist.Setup(b => b.IsTokenBlacklisted(It.IsAny<string>())).Returns(true);

        IssuedNothing(await Exchange(), AuthErrors.InvalidToken);
    }

    [Fact]
    public async Task Handle_WithASubjectTokenWhoseSessionWasRevoked_IsInvalidToken()
    {
        _blacklist.Setup(b => b.IsSessionBlacklisted(_session.Id.ToString())).Returns(true);

        IssuedNothing(await Exchange(), AuthErrors.InvalidToken);
    }

    [Fact]
    public async Task Handle_WithASubjectTokenIssuedBeforeTheUsersSignOutOfEverything_IsInvalidToken()
    {
        _blacklist.Setup(b => b.AreUserTokensBlacklisted(_user.Id, It.IsAny<DateTime>())).Returns(true);

        IssuedNothing(await Exchange(), AuthErrors.InvalidToken);
    }

    [Fact]
    public async Task Handle_WithASubjectTokenWithoutASession_IsInvalidToken()
    {
        var subjectToken = _tokens.Custom(_user.Id, descriptor => descriptor.Audience = ActorCode);

        IssuedNothing(await Exchange(subjectToken), AuthErrors.InvalidToken);
    }

    [Fact]
    public async Task Handle_WithAnUnknownSession_IsInvalidToken() =>
        IssuedNothing(await Exchange(SubjectToken(sessionId: Guid.NewGuid())), AuthErrors.InvalidToken);

    public static TheoryData<string, Func<Guid, Guid, UserSession>> SessionsThatDoNotStand => new()
    {
        { "terminated", (user, actor) => TestHelpers.CreateUserSession(userId: user, applicationId: actor, isActive: false, terminatedAt: DateTime.UtcNow.AddMinutes(-1), terminationReason: "Logout") },
        { "ended but still marked active", (user, actor) => TestHelpers.CreateUserSession(userId: user, applicationId: actor, terminatedAt: DateTime.UtcNow.AddMinutes(-1)) },
        { "inactive", (user, actor) => TestHelpers.CreateUserSession(userId: user, applicationId: actor, isActive: false) },
        { "expired", (user, actor) => TestHelpers.CreateUserSession(userId: user, applicationId: actor, expiresAt: DateTime.UtcNow.AddMinutes(-1)) },
        { "another person's", (_, actor) => TestHelpers.CreateUserSession(userId: Guid.NewGuid(), applicationId: actor) },
        { "of another application", (user, _) => TestHelpers.CreateUserSession(userId: user, applicationId: Guid.NewGuid()) },
        { "a platform session", (user, _) => new UserSession(Guid.NewGuid(), user, null, null, "hash", null, null, DeviceType.Desktop, null, null, null, null, DateTime.UtcNow, DateTime.UtcNow.AddHours(1), DateTime.UtcNow, true, null, null) },
    };

    [Theory]
    [MemberData(nameof(SessionsThatDoNotStand))]
    public async Task Handle_WithASessionThatIsNotAnActiveSessionOfTheActor_IsInvalidToken(string which, Func<Guid, Guid, UserSession> session)
    {
        var row = session(_user.Id, _actor.Id);
        _sessions.Setup(r => r.GetByIdAsync(row.Id, It.IsAny<CancellationToken>())).ReturnsAsync(row);

        var result = await Exchange(SubjectToken(sessionId: row.Id));

        result.FirstError.Code.Should().Be(AuthErrors.InvalidToken.Code, which);
        _published.Should().BeEmpty(which);
    }

    [Fact]
    public async Task Handle_WhenThePersonIsGone_IsInvalidToken()
    {
        _users.Setup(r => r.GetByIdAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync((User?)null);

        IssuedNothing(await Exchange(), AuthErrors.InvalidToken);
    }

    [Theory]
    [InlineData(UserStatus.Inactive)]
    [InlineData(UserStatus.Pending)]
    public async Task Handle_WhenThePersonMayNoLongerBeIssuedCredentials_IsInvalidToken(UserStatus status)
    {
        var user = TestHelpers.CreateUser(id: _user.Id, status: status);
        _users.Setup(r => r.GetByIdAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        IssuedNothing(await Exchange(), AuthErrors.InvalidToken);
    }

    [Fact]
    public async Task Handle_WhenThePersonIsDeleted_IsInvalidToken()
    {
        var user = TestHelpers.CreateUser(id: _user.Id, isDeleted: true, deletedAt: DateTime.UtcNow);
        _users.Setup(r => r.GetByIdAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        IssuedNothing(await Exchange(), AuthErrors.InvalidToken);
    }

    // ===== After step 9: the person's agreement (OI-293 P5, owner decision Q10 (2)) =====

    [Fact]
    public async Task Handle_WhenThePersonNeverAgreed_IsDelegationConsentRequired_AndNoTargetIsRead()
    {
        // A person signed in before the application held a delegation key never saw the page.
        _consents.Setup(r => r.ExistsForAnyOriginAsync(_user.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        IssuedNothing(await Exchange(), AuthErrors.DelegationConsentRequired);
        _applications.Verify(r => r.GetByCodeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never,
            "the refusal comes before step 10, so it tells nothing about which applications exist");
        _pairs.Verify(r => r.FindOpenPairAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _access.Verify(r => r.IsUserEntitledAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _log.Lines.Should().Contain(line => line.Contains(AuthErrors.DelegationConsentRequired.Code)
            && line.Contains(_user.Id.ToString()) && line.Contains(_actor.Id.ToString()));
    }

    [Fact]
    public async Task Handle_AsksForTheAgreementOfThisPersonWithThisActor_ThroughAnyProgramAddress()
    {
        // The stated residual: a session does not record the program address it was signed in
        // through, so an agreement given through another program of the actor lets it pass.
        var result = await Exchange();

        result.IsError.Should().BeFalse();
        _consents.Verify(r => r.ExistsForAnyOriginAsync(_user.Id, _actor.Id, It.IsAny<CancellationToken>()), Times.Once);
        _consents.Verify(r => r.ExistsAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<RedirectOrigin>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_ForAPersonStep9Refuses_AnswersStep9_BeforeTheAgreementIsRead()
    {
        var user = TestHelpers.CreateUser(id: _user.Id, status: UserStatus.Inactive);
        _users.Setup(r => r.GetByIdAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _consents.Setup(r => r.ExistsForAnyOriginAsync(_user.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        IssuedNothing(await Exchange(), AuthErrors.InvalidToken);
        _consents.Verify(r => r.ExistsForAnyOriginAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ===== Steps 10 to 12: the target =====

    [Fact]
    public async Task Handle_WithAnUnknownAudience_IsInvalidTarget() =>
        IssuedNothing(await Exchange(Command(SubjectToken(), audience: "UNKNOWN")), AuthErrors.InvalidTarget);

    [Theory]
    [InlineData("urn:authsystem:machine")]
    [InlineData("https://crm.example.com")]
    [InlineData("CRM CRM")]
    public async Task Handle_WithAnAudienceNoCodeCanBe_IsInvalidTarget_WithoutAnyRead(string audience)
    {
        IssuedNothing(await Exchange(Command(SubjectToken(), audience: audience)), AuthErrors.InvalidTarget);
        _applications.Verify(r => r.GetByCodeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithAnAudienceLongerThanAnyCode_IsInvalidTarget_WithoutAnyRead()
    {
        IssuedNothing(await Exchange(Command(SubjectToken(), audience: new string('A', 101))), AuthErrors.InvalidTarget);
        _applications.Verify(r => r.GetByCodeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithAnInactiveTarget_IsInvalidTarget()
    {
        var inactive = TestHelpers.CreateApplication(id: _target.Id, code: TargetCode, isActive: false);
        _applications.Setup(r => r.GetByCodeAsync(TargetCode, It.IsAny<CancellationToken>())).ReturnsAsync(inactive);

        IssuedNothing(await Exchange(), AuthErrors.InvalidTarget);
    }

    [Fact]
    public async Task Handle_WithTheActorAsItsOwnTarget_IsInvalidTarget()
    {
        // Open to itself and the person entitled to it, so only the actor check can refuse it.
        _pairs.Setup(r => r.FindOpenPairAsync(_actor.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync(OpenPair());
        _access.Setup(r => r.IsUserEntitledAsync(_user.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        IssuedNothing(await Exchange(Command(SubjectToken(), audience: ActorCode)), AuthErrors.InvalidTarget);
        _pairs.Verify(r => r.FindOpenPairAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "the actor is refused as its own target before any pair is read");
    }

    [Fact]
    public async Task Handle_WithAnApplicationHoldingThePlatformAudience_IsInvalidTarget()
    {
        // A deployment may set a code-shaped platform audience, and an application may hold it:
        // the grant never mints a token the platform's own API would take.
        var platform = TestHelpers.CreateApplication(code: UserInfoTokens.CodeShapedPlatformAudience.ToUpperInvariant());
        _applications.Setup(r => r.GetByCodeAsync(platform.Code, It.IsAny<CancellationToken>())).ReturnsAsync(platform);
        _pairs.Setup(r => r.FindOpenPairAsync(platform.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync(OpenPair());
        _access.Setup(r => r.IsUserEntitledAsync(_user.Id, platform.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        IssuedNothing(await Exchange(Command(SubjectToken(), audience: platform.Code)), AuthErrors.InvalidTarget);
    }

    [Fact]
    public async Task Handle_WithAnApplicationHoldingTheRunningPlatformAudience_WhileANewOneIsSaved_IsInvalidTarget()
    {
        // A saved platform audience applies at the next restart: until then the platform still
        // validates, and the token service still mints, with the running one.
        var platform = TestHelpers.CreateApplication(code: UserInfoTokens.CodeShapedPlatformAudience.ToUpperInvariant());
        _applications.Setup(r => r.GetByCodeAsync(platform.Code, It.IsAny<CancellationToken>())).ReturnsAsync(platform);
        _pairs.Setup(r => r.FindOpenPairAsync(platform.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync(OpenPair());
        _access.Setup(r => r.IsUserEntitledAsync(_user.Id, platform.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var saved = new JwtSettings { Issuer = _tokens.Settings.Issuer, Audience = "renamed-api" };

        var result = await Handler(saved).Handle(Command(SubjectToken(), audience: platform.Code), CancellationToken.None);

        IssuedNothing(result, AuthErrors.InvalidTarget);
    }

    [Fact]
    public async Task Handle_WithAnApplicationHoldingASavedPlatformAudience_NotYetApplied_IsInvalidTarget()
    {
        // The running platform audience is the fixture's; a code-shaped one saved for the next
        // restart is the target's code. Only the saved-audience comparison can refuse it
        // (REVIEW 194 F1).
        var target = TestHelpers.CreateApplication(code: "CRM-API");
        _applications.Setup(r => r.GetByCodeAsync(target.Code, It.IsAny<CancellationToken>())).ReturnsAsync(target);
        _pairs.Setup(r => r.FindOpenPairAsync(target.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync(OpenPair());
        _access.Setup(r => r.IsUserEntitledAsync(_user.Id, target.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var saved = new JwtSettings { Issuer = _tokens.Settings.Issuer, Audience = "crm-api" };

        var result = await Handler(saved).Handle(Command(SubjectToken(), audience: target.Code), CancellationToken.None);

        _tokens.Service.PlatformAudience.Should().Be(UserInfoTokens.CodeShapedPlatformAudience, "the running audience is not the target's");
        IssuedNothing(result, AuthErrors.InvalidTarget);
    }

    [Fact]
    public async Task Handle_WithATargetNotOpenToTheActor_IsInvalidTarget()
    {
        _pairs.Setup(r => r.FindOpenPairAsync(_target.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync((DelegationPairRow?)null);

        IssuedNothing(await Exchange(), AuthErrors.InvalidTarget);
    }

    [Fact]
    public async Task Handle_WhenThePersonIsNotEntitledToTheTarget_IsInvalidTarget()
    {
        _access.Setup(r => r.IsUserEntitledAsync(_user.Id, _target.Id, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        IssuedNothing(await Exchange(), AuthErrors.InvalidTarget);
    }

    [Fact]
    public async Task Handle_TheThreeTargetRefusals_AnswerTheSameCode_SoNoneTellsWhichApplicationsExistOrAreOpen()
    {
        var unknown = await Exchange(Command(SubjectToken(), audience: "UNKNOWN"));
        _pairs.Setup(r => r.FindOpenPairAsync(_target.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync((DelegationPairRow?)null);
        var closed = await Exchange();
        _pairs.Setup(r => r.FindOpenPairAsync(_target.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync(OpenPair());
        _access.Setup(r => r.IsUserEntitledAsync(_user.Id, _target.Id, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var notEntitled = await Exchange();

        new[] { unknown, closed, notEntitled }.Select(result => (result.FirstError.Code, result.FirstError.Type))
            .Should().AllBeEquivalentTo((AuthErrors.InvalidTarget.Code, ErrorType.Validation));
    }

    // ===== Step 13: what the target demands of the session =====

    [Fact]
    public async Task Handle_WhenTheTargetRequiresTwoStepsUnderEnforce_AndTheSessionProvedOne_IsTwoFactorRequired()
    {
        Demand(_target, twoSteps: true);

        IssuedNothing(await Exchange(), ApplicationErrors.TwoFactorRequired);
    }

    [Fact]
    public async Task Handle_WhenTheTargetRequiresTwoStepsUnderMonitor_AndTheSessionProvedOne_IssuesAndLogsTheWouldRequire()
    {
        Demand(_target, twoSteps: true);
        _idp.ApplicationMfaEnforcement = nameof(ApplicationMfaEnforcementMode.Monitor);

        var result = await Exchange();

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        _log.Lines.Should().Contain(line => line.Contains(AppMfaSignalCodes.WouldRequire) && line.Contains("token-exchange"));
    }

    [Fact]
    public async Task Handle_WhenTheTargetRequiresTwoSteps_AndTheSessionProvedTwo_Issues()
    {
        Demand(_target, twoSteps: true);
        var twoSteps = TestHelpers.CreateUserSession(
            userId: _user.Id, applicationId: _actor.Id, methods: AuthenticationMethods.Password.With(AuthenticationMethods.Totp));
        _sessions.Setup(r => r.GetByIdAsync(twoSteps.Id, It.IsAny<CancellationToken>())).ReturnsAsync(twoSteps);

        var result = await Exchange(SubjectToken(sessionId: twoSteps.Id));

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
    }

    [Fact]
    public async Task Handle_WhenTheTargetDemandsARecentSignIn_IsReauthenticationRequired()
    {
        // Owner decision Q6 (a): a window set after the pair was opened closes nothing, so this
        // check is the only guard for it.
        Demand(_target, window: 15);

        IssuedNothing(await Exchange(), AuthErrors.ReauthenticationRequired);
    }

    [Fact]
    public async Task Handle_WhenAClosedTargetDemandsARecentSignIn_IsInvalidTarget_NotTheWindowsCode()
    {
        // The demands are read only after the three target checks, so they tell nothing to an
        // actor that is not paired.
        Demand(_target, twoSteps: true, window: 15);
        _pairs.Setup(r => r.FindOpenPairAsync(_target.Id, _actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync((DelegationPairRow?)null);

        IssuedNothing(await Exchange(), AuthErrors.InvalidTarget);
    }

    // ===== OI-293 P3: the person enters the target =====

    [Fact]
    public async Task Handle_WhenAdmitted_GivesTheTargetsDefaultRole_AfterStep13_AndBeforeTheAuthorityIsRead()
    {
        var calls = new List<string>();
        _access.Setup(r => r.IsUserEntitledAsync(_user.Id, _target.Id, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("entitled"))
            .ReturnsAsync(true);
        _defaultMemberRole.Setup(g => g.GrantOnEntryAsync(_target, _user.Id, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("grant"))
            .Returns(Task.CompletedTask);
        _claims.Setup(r => r.ResolveAsync(_user.Id, _target.Id, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("resolve"))
            .ReturnsAsync(new TokenClaims(["crm-agent"], ["crm:contacts:read"], [], null));

        var result = await Exchange();

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        _defaultMemberRole.Verify(g => g.GrantOnEntryAsync(_target, _user.Id, It.IsAny<CancellationToken>()), Times.Once,
            "the target, never the actor: the person enters the target");
        calls.Should().Equal(["entitled", "grant", "resolve"], "the issued token already carries the role");
    }

    [Fact]
    public async Task Handle_WhenTheTargetRequiresTwoStepsUnderMonitor_StillGivesTheRole_AsTheTokenIsIssued()
    {
        _idp.ApplicationMfaEnforcement = nameof(ApplicationMfaEnforcementMode.Monitor);
        Demand(_target, twoSteps: true);

        (await Exchange()).IsError.Should().BeFalse();

        _defaultMemberRole.Verify(g => g.GrantOnEntryAsync(_target, _user.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>Collects every formatted log line, to prove what is never written.</summary>
    private sealed class CollectingLogger : ILogger<TokenExchangeCommandHandler>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }
}
