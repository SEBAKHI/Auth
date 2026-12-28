using System.Security.Cryptography;
using System.Text;
using System.Web;
using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Authorize;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Authentication.RefreshToken;
using Auth.Application.Features.Authentication.ServerSignOut;
using Auth.Application.Features.Authentication.TokenExchange;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Authentication;
using Auth_API.Tests.Authentication.ClientCredentials;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.Authentication.ConfidentialClients;

/// <summary>
/// ADR 0010 end to end inside the process: one application with a website address and a phone
/// app's address, both server-side. A person signs in from a browser, the application's server
/// redeems the code with its key and refreshes while the clock is walked. The handlers, the login
/// response builder, the client authenticator, the revocation service and the IdP session reader
/// are the real ones; only the tables are in memory.
/// </summary>
public sealed class AppSignInTests : IDisposable
{
    private const string WebsiteUri = "https://shop.example.com/bff/callback";
    private const string AppUri = "https://shop.example.com/bff/app/callback";
    private const string PublicUri = "https://shop.example.com/spa/callback";
    private const string OriginalUrl = "https://auth.example.com/api/v1/auth/authorize?client_id=x";
    private const string Accounts = "https://accounts.example.com";
    private const string Verifier = "vvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvv";
    private const string BrowserAddress = "198.51.100.23";
    private const string ServerAddress = "203.0.113.7";
    private const string Agent = "Mozilla/5.0 (iPhone; CPU iPhone OS 26_0 like Mac OS X) AppleWebKit/605.1.15 Mobile Safari/604.1";
    private const int SevenDays = 604800;

    private readonly MachineCredentials _signInKey = new();
    private readonly Auth.Domain.Entities.Application _application = TestHelpers.CreateApplication(code: MachineCredentials.ClientId);
    private User _user = TestHelpers.CreateUser(email: "person@example.com");

    private readonly AdjustableTimeProvider _clock = new();
    private readonly InMemoryAuthorizationCodes _codes = new();
    private readonly InMemoryRefreshTokenRepository _tokens = new();
    private readonly InMemoryIdpSessionRepository _idpSessions = new();
    private readonly Mock<IAuthorizationRequestRepository> _requests = new();
    private AuthorizationRequest? _storedRequest;
    private readonly List<UserSession> _sessions = [];

    private readonly Mock<IUserSessionRepository> _sessionRepository = new();
    private readonly Mock<IApplicationMachineKeyRepository> _keys = new();
    private readonly Mock<IClientAssertionJtiStore> _jtis = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IApplicationAccessRepository> _access = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly FakeCredentialHasher _hashes = new();
    private readonly Mock<IJwtTokenService> _jwt = new();
    private readonly Mock<ITokenClaimsResolver> _claims = new();

    private readonly JwtSettings _jwtSettings = new()
    {
        Issuer = MachineCredentials.Issuer,
        AccessTokenLifetimeMinutes = 15,
        RefreshTokenLifetimeDays = 7,
        RotateRefreshTokens = true,
        ApplicationRefreshReplayGraceSeconds = 30,
    };

    private readonly IdentityProviderSettings _settings = new()
    {
        AccountsBaseUrl = Accounts,
        AppRedirectUris = [AppUri]
    };

    private int _issued;

    public AppSignInTests()
    {
        _clock.Advance(TimeSpan.Zero);
        _application.LoadRedirectUris([PublicUri]);
        _application.LoadConfidentialRedirectUris([WebsiteUri, AppUri]);
        _applications.Setup(r => r.GetByCodeAsync(MachineCredentials.ClientId, It.IsAny<CancellationToken>())).ReturnsAsync(_application);
        _applications.Setup(r => r.GetByIdAsync(_application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_application);
        _access.Setup(r => r.IsUserEntitledAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _users.Setup(r => r.GetByIdAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(() => _user);
        _hashes.MapAll(value => "hash:" + value);

        _keys.Setup(r => r.GetActiveByKidAsync(_signInKey.Kid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MachineKeyCredential(
                new ApplicationMachineKey(
                    Guid.NewGuid(), _application.Id, _signInKey.Kid, null, MachineClients.SigningAlgorithm,
                    _signInKey.PublicKey.PublicKeyJwk, DateTime.UtcNow.AddDays(-1), Guid.NewGuid(), null, null, null, null,
                    MachineKeyPurpose.SignIn),
                MachineCredentials.ClientId));
        _jtis.Setup(s => s.TryConsumeAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _claims.Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TokenClaims([], [], []));
        _jwt.Setup(s => s.GenerateAccessToken(
                It.IsAny<User>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IEnumerable<string>>(),
                It.IsAny<AccessTokenAuthentication>(), It.IsAny<Guid?>(),
                It.IsAny<IEnumerable<(Guid OrganizationId, string Code)>?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<TokenOrganization?>()))
            .Returns("access-token");
        // The real generator's shape (OI-142): 64 lowercase hex characters, which a handle must be.
        _jwt.Setup(s => s.GenerateRefreshToken()).Returns(() => (++_issued).ToString("x64"));
        _jwt.Setup(s => s.GetTokenId(It.IsAny<string>())).Returns("jti");
        _requests
            .Setup(r => r.TryCreateAsync(It.IsAny<AuthorizationRequest>(), It.IsAny<PendingRequestCeiling>(), It.IsAny<CancellationToken>()))
            .Callback((AuthorizationRequest request, PendingRequestCeiling _, CancellationToken _) => _storedRequest = request)
            .ReturnsAsync((PendingRequestRefusal?)null);
        _requests
            .Setup(r => r.GetLiveByHandleHashAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _storedRequest);

        _sessionRepository.WritesSignIns((session, token) =>
        {
            _sessions.Add(session);
            _tokens.Seed(token);
        });
        // The ending of one session and of all of a person's, as their SQL does it: the row first.
        _sessionRepository
            .Setup(r => r.TerminateAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((Guid id, Guid _, string _, CancellationToken _) => _tokens.EndedSessions.Add(id))
            .ReturnsAsync(true);
        _sessionRepository
            .Setup(r => r.TerminateWithBrowsersAsync(It.IsAny<Guid>(), It.IsAny<SessionEnding>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, SessionEnding _, CancellationToken _) => _sessions.ForEach(s => _tokens.EndedSessions.Add(s.Id)))
            .ReturnsAsync(() => [.. _sessions]);
    }

    public void Dispose() => _signInKey.Dispose();

    // --- the real components ---

    private IdpSessionReader Reader() => new(
        _idpSessions, _hashes, TestHelpers.CreateOptions(_settings), _clock, NullLogger<IdpSessionReader>.Instance);

    private ClientAuthenticator Authenticator() => new(
        _keys.Object, _jtis.Object, new ClientAssertionVerifier(TimeProvider.System),
        TestHelpers.CreateOptions(_jwtSettings), NullLogger<ClientAuthenticator>.Instance);

    private CredentialRevocationService Revocation() => new(
        _sessionRepository.Object, _tokens, _idpSessions, Mock.Of<ITokenBlacklistService>(), _hashes,
        TestHelpers.CreateOptions(_jwtSettings), Reader(), TestHelpers.CreateOptions(_settings),
        Mock.Of<IPublisher>(), _clock, NullLogger<CredentialRevocationService>.Instance);

    private LoginResponseBuilder Builder() => new(
        _claims.Object, TestHelpers.CreatePlatformMfaPolicy(), _jwt.Object, _hashes, Mock.Of<IAccountLockout>(),
        Mock.Of<ILoginAttemptRepository>(), _sessionRepository.Object, _idpSessions,
        Mock.Of<IUserKnownDeviceRepository>(), Mock.Of<IGeoIpLookup>(),
        Mock.Of<ICredentialRevocationService>(), Mock.Of<IPublisher>(),
        TestHelpers.CreateOptions(_jwtSettings), TestHelpers.CreateOptions(_settings),
        TestHelpers.CreateOptions(new NotificationSettings()), TestHelpers.CreateOptions(new SessionSettings()),
        _clock, TestHelpers.BrowserSignIn(), TestHelpers.ClientAddress(), NullLogger<LoginResponseBuilder>.Instance);

    private AuthorizeCommandHandler AuthorizeHandler() => new(
        _applications.Object, _access.Object, Reader(), _codes, _requests.Object, _users.Object, _jwt.Object, _hashes,
        new StepUpTicketService(TestCredentialHashers.SingleKey()), TestAppMfa.Tickets(), TestAppMfa.Policy(), Mock.Of<IOrganizationRepository>(),
        new OrganizationCreatorRoleCheck(new ApplicationRoleUsabilityCheck(
            Mock.Of<IRoleRepository>(), Mock.Of<IPermissionRepository>())),
        TestDelegationConsent.NotRequired(), new TestAuthorizationRequestLimits(),
        TestHelpers.CreateOptions(_settings), _clock, NullLogger<AuthorizeCommandHandler>.Instance);

    // --- the steps ---

    private async Task<string> SignInInTheBrowser(bool ticked = false)
    {
        var signedIn = await Builder().BuildAsync(
            _user, BrowserAddress, Agent, "device", AuthenticationMethods.Password, passwordProven: true, CancellationToken.None,
            persistent: ticked);
        signedIn.IsError.Should().BeFalse();
        return signedIn.Value.IdpSessionToken!;
    }

    private Task<ErrorOr<AuthorizeResult>> Authorize(string? idpToken, string redirectUri, string? prompt = null) =>
        AuthorizeHandler().Handle(
            new AuthorizeCommand("code", MachineCredentials.ClientId, redirectUri, Challenge(Verifier), "S256", "state",
                idpToken, OriginalUrl, BrowserAddress, Prompt: prompt, Scope: "openid", UserAgent: Agent),
            CancellationToken.None);

    private async Task<string> CodeFor(string idpToken, string redirectUri)
    {
        var authorized = await Authorize(idpToken, redirectUri);
        authorized.IsError.Should().BeFalse(authorized.IsError ? authorized.FirstError.Code : null);
        return HttpUtility.ParseQueryString(new Uri(authorized.Value.RedirectUrl).Query)["code"]!;
    }

    private Task<ErrorOr<OAuthTokenResponse>> Exchange(string code, string redirectUri, bool withKey = true) =>
        new ExchangeAuthorizationCodeCommandHandler(
                _codes, _applications.Object, _access.Object, _users.Object, _idpSessions, _hashes, Builder(),
                Revocation(), Authenticator(), Mock.Of<IDefaultMemberRoleGranter>(),
                TestHelpers.CreateOptions(_settings), NullLogger<ExchangeAuthorizationCodeCommandHandler>.Instance)
            .Handle(new ExchangeAuthorizationCodeCommand(
                    code, redirectUri, MachineCredentials.ClientId, Verifier, ServerAddress, "shop-server/1.0", null,
                    ClientAssertionType: withKey ? ClientAuthenticator.JwtBearerAssertionType : null,
                    ClientAssertion: withKey ? _signInKey.Assertion() : null),
                CancellationToken.None);

    private async Task<OAuthTokenResponse> SignIn(string redirectUri, bool ticked = false)
    {
        var exchanged = await Exchange(await CodeFor(await SignInInTheBrowser(ticked), redirectUri), redirectUri);
        exchanged.IsError.Should().BeFalse(exchanged.IsError ? exchanged.FirstError.Code : null);
        return exchanged.Value;
    }

    private Task<ErrorOr<TokenResponse>> Refresh(string refreshToken, bool withKey = true) =>
        new RefreshTokenCommandHandler(
                _users.Object, _tokens, _claims.Object, TestHelpers.CreatePlatformMfaPolicy(),
                _applications.Object, _access.Object, _jwt.Object, _hashes,
                _sessionRepository.Object, Revocation(), Reader(), Authenticator(), Mock.Of<IPublisher>(),
                TestHelpers.CreateOptions(_jwtSettings), TestHelpers.CreateOptions(_settings),
                NullLogger<RefreshTokenCommandHandler>.Instance)
            .Handle(new RefreshTokenCommand(refreshToken, ServerAddress, "shop-server/1.0",
                    ClientAssertionType: withKey ? ClientAuthenticator.JwtBearerAssertionType : null,
                    ClientAssertion: withKey ? _signInKey.Assertion() : null),
                CancellationToken.None);

    private async Task<TokenResponse> RefreshWorks(string refreshToken, string because)
    {
        var refreshed = await Refresh(refreshToken);
        refreshed.IsError.Should().BeFalse(because + (refreshed.IsError ? $" ({refreshed.FirstError.Code})" : ""));
        return refreshed.Value;
    }

    private async Task RefreshIsRefused(string refreshToken, Error expected, string because)
    {
        var refreshed = await Refresh(refreshToken);
        refreshed.IsError.Should().BeTrue(because);
        refreshed.FirstError.Code.Should().Be(expected.Code, because);
    }

    /// <summary>
    /// Time goes by for everyone: the IdP sessions are read by the test's clock, and the refresh
    /// tokens, which are read by the system's, become that much older.
    /// </summary>
    private void Pass(TimeSpan time)
    {
        _clock.Advance(time);
        foreach (var row in _tokens.Rows.ToList())
        {
            _tokens.Seed(TestHelpers.CreateRefreshToken(
                row.Id, row.UserId, row.TokenHash, row.JwtId, row.ApplicationId, row.DeviceInfo, row.IpAddress,
                row.CreatedAt - time, row.ExpiresAt - time, row.RevokedAt - time, row.RevokedBy, row.ReplacedByTokenHash,
                row.ReasonRevoked, row.SessionId, row.Scope, row.IdpSessionId, row.RequiresClientAuthentication));
        }
    }

    private RefreshToken Stored(string refreshToken) => _tokens.ByHash("hash:" + refreshToken);

    private static string Challenge(string verifier) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // ===== The phone app's address: its own fixed end =====

    [Theory]
    [InlineData(StaySignedInPolicy.PersonChooses, false)]
    [InlineData(StaySignedInPolicy.PersonChooses, true)]
    [InlineData(StaySignedInPolicy.AlwaysBrowserSession, false)]
    [InlineData(StaySignedInPolicy.AlwaysStaySignedIn, false)]
    public async Task TheApp_StaysSignedIn_Unused_PastTheBrowsersLimits_WhateverStaySignedInModeSays(
        StaySignedInPolicy mode, bool ticked)
    {
        _settings.StaySignedInMode = mode.ToString();
        var signedIn = await SignIn(AppUri, ticked);
        signedIn.RefreshExpiresIn.Should().Be(SevenDays, "the app is told what is left, and the mode does not change it");
        var stored = Stored(signedIn.RefreshToken);
        stored.HasFixedEnd.Should().BeTrue();
        stored.IdpSessionId.Should().Be(stored.SessionId,
            "it is tied to itself: a version that does not know it finds no such IdP session, and refuses it");

        Pass(TimeSpan.FromMinutes(31));
        var first = await RefreshWorks(signedIn.RefreshToken, "31 minutes without use end the browser's session, not the app's");

        Pass(TimeSpan.FromHours(11));
        var second = await RefreshWorks(first.RefreshToken, "11 hours are past the browser session's maximum");

        Pass(TimeSpan.FromDays(6));
        await RefreshWorks(second.RefreshToken, "six more days are still inside the seven");
    }

    [Fact]
    public async Task TheApp_EndsSevenDaysAfterTheSignIn_HoweverMuchItWasUsed_AndIsToldWhatIsLeft()
    {
        var signedIn = await SignIn(AppUri);
        var token = signedIn.RefreshToken;
        var passed = TimeSpan.Zero;

        for (var half = TimeSpan.FromHours(12); passed + half < TimeSpan.FromDays(7);)
        {
            Pass(half);
            passed += half;
            var end = Stored(token).ExpiresAt;
            var refreshed = await RefreshWorks(token, $"{passed.TotalHours} hours in");

            refreshed.RefreshExpiresIn.Should().BeInRange(
                SevenDays - (int)passed.TotalSeconds - 30, SevenDays - (int)passed.TotalSeconds,
                "the time left only goes down");
            Stored(refreshed.RefreshToken).ExpiresAt.Should().Be(end, "a refresh inherits the end to the tick, never extends it");
            token = refreshed.RefreshToken;
        }

        Pass(TimeSpan.FromHours(12));

        await RefreshIsRefused(token, AuthErrors.RefreshTokenExpired, "seven days after the sign-in the person signs in again");
    }

    [Fact]
    public async Task TheApp_InItsLastMoment_IsNeverToldZero()
    {
        var signedIn = await SignIn(AppUri);
        // Half a second left, whatever the test took so far.
        Pass(Stored(signedIn.RefreshToken).ExpiresAt - DateTime.UtcNow - TimeSpan.FromMilliseconds(500));

        var refreshed = await Refresh(signedIn.RefreshToken);

        if (!refreshed.IsError) // A slow machine may already be past the end, and is then refused.
        {
            refreshed.Value.RefreshExpiresIn.Should().Be(1);
        }
    }

    [Fact]
    public async Task TheApp_TakesTheConfiguredLifetime_NotTheRefreshTokens()
    {
        _settings.AppSignInLifetimeHours = 16;
        _jwtSettings.RefreshTokenLifetimeDays = 30;

        var signedIn = await SignIn(AppUri);

        signedIn.RefreshExpiresIn.Should().Be(16 * 3600);
        var session = _sessions.Single(s => s.ApplicationId == _application.Id);
        (session.ExpiresAt - session.CreatedAt).Should().Be(TimeSpan.FromHours(16), "the session row ends with it");
        Pass(TimeSpan.FromHours(15));
        var refreshed = await RefreshWorks(signedIn.RefreshToken, "15 hours in");
        Pass(TimeSpan.FromHours(2));
        await RefreshIsRefused(refreshed.RefreshToken, AuthErrors.RefreshTokenExpired, "17 hours in");
    }

    [Fact]
    public async Task TheApp_KeepsItsEnd_WhenTheSettingsAreTakenAwayLater()
    {
        // The rollback: a sign-in that no session ends any more would otherwise live for as long
        // as it is used.
        var signedIn = await SignIn(AppUri);
        _settings.AppRedirectUris = [];
        _settings.AppSignInLifetimeHours = new IdentityProviderSettings().AppSignInLifetimeHours;

        Pass(TimeSpan.FromDays(6));
        var refreshed = await RefreshWorks(signedIn.RefreshToken, "the sign-in already made goes on");
        Pass(TimeSpan.FromDays(2));

        await RefreshIsRefused(refreshed.RefreshToken, AuthErrors.RefreshTokenExpired, "and still ends seven days after it was made");
    }

    [Fact]
    public async Task TheApp_ALostAnswerRetried_InheritsTheSameEnd()
    {
        var signedIn = await SignIn(AppUri);
        Pass(TimeSpan.FromDays(3));
        var end = Stored(signedIn.RefreshToken).ExpiresAt;
        await RefreshWorks(signedIn.RefreshToken, "the answer that got lost");

        var retried = await RefreshWorks(signedIn.RefreshToken, "the retry, inside the replay grace");

        Stored(retried.RefreshToken).ExpiresAt.Should().Be(end);
    }

    [Fact]
    public async Task TheApp_LeavesTheBrowsersOwnSession_AsAnyOther()
    {
        var idpToken = await SignInInTheBrowser();
        var exchanged = await Exchange(await CodeFor(idpToken, AppUri), AppUri);
        Pass(TimeSpan.FromMinutes(20));
        await RefreshWorks(exchanged.Value.RefreshToken, "the app is at work");
        Pass(TimeSpan.FromMinutes(20));

        var again = await Authorize(idpToken, WebsiteUri);

        again.Value.IsLoginRedirect.Should().BeTrue(
            "the app's use is not the browser's: 40 minutes without a use of its own end the browser's session");
    }

    // ===== What ends it, as any other =====

    [Fact]
    public async Task TheApp_EndsWhenItsSessionIsEnded()
    {
        var signedIn = await SignIn(AppUri);
        await Revocation().TerminateSessionAsync(
            Stored(signedIn.RefreshToken).SessionId!.Value, _user.Id, _user.Id, "Ended by the person", CancellationToken.None);

        await RefreshIsRefused(signedIn.RefreshToken, AuthErrors.RefreshTokenRevoked, "the person ended it from another device");
    }

    [Fact]
    public async Task TheApp_EndsWhenTheAccountIsLocked()
    {
        var signedIn = await SignIn(AppUri);
        _user = TestHelpers.CreateUser(id: _user.Id, email: "person@example.com", status: UserStatus.Locked);

        await RefreshIsRefused(signedIn.RefreshToken, UserErrors.AccountLocked, "an administrator locked the account");
        Stored(signedIn.RefreshToken).IsRevoked.Should().BeTrue();
    }

    [Fact]
    public async Task TheApp_EndsWhenEveryCredentialIsRevoked_AsAPasswordChangeDoes()
    {
        var signedIn = await SignIn(AppUri);
        await Revocation().RevokeAllCredentialsAsync(_user.Id, _user.Id, "Password changed", CancellationToken.None);

        await RefreshIsRefused(signedIn.RefreshToken, AuthErrors.RefreshTokenRevoked, "the password was changed");
    }

    [Fact]
    public async Task TheApp_SignsOutAlone_AndTheBrowserIsNotSaidToBeSignedOut()
    {
        var idpToken = await SignInInTheBrowser();
        var signedIn = (await Exchange(await CodeFor(idpToken, AppUri), AppUri)).Value;

        var signedOut = await new ServerSignOutCommandHandler(
                Authenticator(), _tokens, _hashes, Revocation(), Mock.Of<IPublisher>(),
                TestHelpers.CreateOptions(_jwtSettings), TimeProvider.System, NullLogger<ServerSignOutCommandHandler>.Instance)
            .Handle(new ServerSignOutCommand(signedIn.RefreshToken, MachineCredentials.ClientId,
                ClientAuthenticator.JwtBearerAssertionType, _signInKey.Assertion(), ServerAddress), CancellationToken.None);

        signedOut.Value.SsoSessionEnded.Should().BeFalse();
        await RefreshIsRefused(signedIn.RefreshToken, AuthErrors.RefreshTokenRevoked, "the app signed out");
        (await Authorize(idpToken, WebsiteUri)).Value.IsLoginRedirect.Should().BeFalse("the browser is still signed in");
    }

    [Fact]
    public async Task TheAppsCode_RedeemedAfterTheBrowserSignedOut_IssuesNothing()
    {
        // The session is not linked, and is still asked: a code issued before the sign-out buys nothing after it.
        var idpToken = await SignInInTheBrowser();
        var code = await CodeFor(idpToken, AppUri);
        await Revocation().RevokeIdpSessionAsync(idpToken, CancellationToken.None);

        var exchanged = await Exchange(code, AppUri);

        exchanged.FirstError.Code.Should().Be(AuthErrors.AuthorizationCodeInvalid.Code);
    }

    [Fact]
    public async Task TheAppsCode_WithoutTheServersKey_IsRefused_AndStaysTheServers()
    {
        var code = await CodeFor(await SignInInTheBrowser(), AppUri);

        (await Exchange(code, AppUri, withKey: false)).FirstError.Code.Should().Be(AuthErrors.InvalidClient.Code);

        _sessions.Should().NotContain(s => s.ApplicationId == _application.Id, "nothing was issued");
        (await Exchange(code, AppUri)).IsError.Should().BeFalse("the server that holds the key still redeems it");
    }

    [Fact]
    public async Task TheApp_IsHeldToTheTwoStepRequirement_AsAnyOther()
    {
        var code = await CodeFor(await SignInInTheBrowser(), AppUri);
        _applications.Setup(r => r.GetByCodeAsync(MachineCredentials.ClientId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Auth.Domain.Entities.Application(
                _application.Id, _application.Code, "Shop", null, "https://shop.example.com", null, null,
                isActive: true, allowSelfRegistration: false, requireTwoFactor: true,
                requireEmailVerification: false, sessionTimeoutMinutes: 60, maxConcurrentSessions: 5,
                DateTime.UtcNow, Guid.NewGuid(), null, null, ApplicationAccessMode.Everyone));
        _settings.ApplicationMfaEnforcement = nameof(ApplicationMfaEnforcementMode.Enforce);

        (await Exchange(code, AppUri)).FirstError.Code.Should().Be(ApplicationErrors.TwoFactorRequired.Code);
    }

    // ===== Every other address: as before, to the letter =====

    public static TheoryData<string, string[]> OrdinaryAddresses => new()
    {
        { WebsiteUri, [AppUri] },
        { WebsiteUri, [] },
        { AppUri, [] },
        { AppUri, [AppUri + "/"] },
        { AppUri, ["https://shop.example.com/bff/App/callback"] },
        { AppUri, ["https://shop.example.com/bff/app/callbac"] },
        { AppUri, ["https://shop.example.com/bff/"] },
        // Listed, but not a server-side address: only a server that proves its key holds a sign-in like this.
        { PublicUri, [PublicUri] },
    };

    [Theory]
    [MemberData(nameof(OrdinaryAddresses))]
    public async Task AnyOtherAddress_IsLinkedToTheBrowsersSession_Slides_AndEndsWithIt(string redirectUri, string[] listed)
    {
        _settings.AppRedirectUris = listed;
        _settings.AppSignInLifetimeHours = 1;

        var signedIn = await SignIn(redirectUri);

        signedIn.RefreshExpiresIn.Should().Be(SevenDays);
        Stored(signedIn.RefreshToken).IdpSessionId.Should().NotBeNull("it ends with the browser's session");
        Stored(signedIn.RefreshToken).HasFixedEnd.Should().BeFalse();

        Pass(TimeSpan.FromMinutes(20));
        var first = await RefreshWorks(signedIn.RefreshToken, "20 minutes in");
        first.RefreshExpiresIn.Should().Be(SevenDays, "every refresh starts the refresh token's lifetime again");
        Pass(TimeSpan.FromMinutes(20));
        var second = await RefreshWorks(first.RefreshToken, "its use counts as the browser session's");
        Pass(TimeSpan.FromMinutes(31));
        await RefreshIsRefused(second.RefreshToken, AuthErrors.RefreshTokenRevoked, "31 minutes without use end the browser's session, and it with it");
    }

    [Theory]
    [InlineData("an application's, from before the link existed")]
    [InlineData("an application's, from before the link existed, bound to its key since")]
    [InlineData("a platform sign-in without an Origin")]
    public async Task AnyOtherUnlinkedSignIn_StillSlides(string kind)
    {
        var platform = kind.StartsWith("a platform", StringComparison.Ordinal);
        var bound = kind.EndsWith("since", StringComparison.Ordinal);
        _tokens.Seed(TestHelpers.CreateRefreshToken(
            userId: _user.Id, tokenHash: "hash:old", sessionId: Guid.NewGuid(), applicationId: platform ? null : _application.Id,
            scope: platform ? null : "openid", expiresAt: DateTime.UtcNow.AddDays(1), requiresClientAuthentication: bound));

        var refreshed = await Refresh("old", withKey: bound);

        refreshed.IsError.Should().BeFalse(refreshed.IsError ? refreshed.FirstError.Code : null);
        refreshed.Value.RefreshExpiresIn.Should().Be(SevenDays);
        Stored(refreshed.Value.RefreshToken).ExpiresAt.Should().BeCloseTo(DateTime.UtcNow.AddDays(7), TimeSpan.FromSeconds(30));
    }

    // ===== The accounts page =====

    [Theory]
    [InlineData(null)]
    [InlineData("create")]
    [InlineData("login")]
    [InlineData("login create")]
    public async Task TheAppsPage_IsTheSignInPage_WithTheWord_EvenWhenRegistrationIsAsked(string? prompt)
    {
        var result = await Authorize(idpToken: null, AppUri, prompt);

        result.Value.RedirectUrl.Should().MatchRegex(
            $"^{Accounts}/login\\?client_id={MachineCredentials.ClientId}&auth_request=[0-9a-f]{{64}}&sign_in_only=true$");
        result.Value.RedirectUrl.Split('?')[1].Should().NotContain("://", "a firewall reads an address in a parameter as an inclusion (OI-145)");
    }

    [Fact]
    public async Task TheAppsPage_InTheReturnToShape_CarriesTheWordOutsideTheRequest()
    {
        _settings.AuthorizationRequestHandlesEnabled = false;

        var result = await Authorize(idpToken: null, AppUri);

        result.Value.RedirectUrl.Should().Be(
            $"{Accounts}/login?returnTo={Uri.EscapeDataString(OriginalUrl)}&sign_in_only=true",
            "the request goes back as it came, without the word");
    }

    [Fact]
    public async Task TheAppsPage_AfterAResume_StillCarriesTheWord()
    {
        var sent = await Authorize(idpToken: null, AppUri);
        var query = HttpUtility.ParseQueryString(new Uri(sent.Value.RedirectUrl).Query);

        var resumed = await AuthorizeHandler().Handle(
            new ResumeAuthorizationCommand(
                query["client_id"], query["auth_request"], SkipOrganization: false, IdpSessionToken: null, StepUpTicket: null, BrowserAddress),
            CancellationToken.None);

        resumed.Value.RedirectUrl.Should().Be(sent.Value.RedirectUrl, "the server decides it again from the stored address");
    }

    [Theory]
    [MemberData(nameof(OrdinaryAddresses))]
    public async Task AnyOtherAddressesPage_IsAsBefore(string redirectUri, string[] listed)
    {
        _settings.AppRedirectUris = listed;

        var signIn = await Authorize(idpToken: null, redirectUri);
        var register = await Authorize(idpToken: null, redirectUri, prompt: "create");

        signIn.Value.RedirectUrl.Should().MatchRegex(
            $"^{Accounts}/login\\?client_id={MachineCredentials.ClientId}&auth_request=[0-9a-f]{{64}}$");
        register.Value.RedirectUrl.Should().MatchRegex(
            $"^{Accounts}/register\\?client_id={MachineCredentials.ClientId}&auth_request=[0-9a-f]{{64}}$");
    }
}
