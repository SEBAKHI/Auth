using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.RefreshToken;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Infrastructure.Security;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Security.Keyring;
using ErrorOr;
using MediatR;
using RefreshTokenEntity = Auth.Domain.Entities.RefreshToken;

namespace Auth_API.Tests.Authentication.Commands;

/// <summary>
/// S14: a renewal the browser named, asked again because its answer never arrived. It is known by the id
/// it carries and gets the answer it was given, however often and however late; anything else is judged as
/// it was before renewals had names. The hasher and the table's own conditions are the real ones.
/// </summary>
public class NamedRenewalTests
{
    private const string First = "t0";
    private static readonly TimeSpan LongAfterTheWindow = TimeSpan.FromHours(3);

    private readonly InMemoryRefreshTokenRepository _tokens = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IUserSessionRepository> _sessions = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IApplicationAccessRepository> _access = new();
    private readonly Mock<IJwtTokenService> _jwt = new();
    private readonly Mock<ITokenClaimsResolver> _claims = new();
    private readonly Mock<ICredentialRevocationService> _revocation = new();
    private readonly CapturingLogger<RefreshTokenCommandHandler> _log = new();
    private readonly JwtSettings _settings = new()
    {
        AccessTokenLifetimeMinutes = 15,
        RefreshTokenLifetimeDays = 7,
        RotateRefreshTokens = true
    };

    private readonly User _user = TestHelpers.CreateUser();
    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly Guid _id = Guid.NewGuid();
    private KeyringCredentialHasher _hasher = TestCredentialHashers.Over(KeyringTestRings.SingleKey());
    private Func<Task>? _duringTheMint;
    private int _random;

    public NamedRenewalTests()
    {
        _users.Setup(r => r.GetByIdAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_user);
        _access.Setup(r => r.IsUserEntitledAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _claims.Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                // Between the read of the token and its rotation.
                if (_duringTheMint is { } other)
                {
                    _duringTheMint = null;
                    await other();
                }

                return new TokenClaims([], [], []);
            });
        _sessions.Setup(r => r.TouchOnRefreshAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, Guid _, DateTime _, DateTime _, CancellationToken _) => !_tokens.EndedSessions.Contains(id));
        _jwt.Setup(s => s.GenerateAccessToken(
                It.IsAny<User>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IEnumerable<string>>(),
                It.IsAny<AccessTokenAuthentication>(), It.IsAny<Guid?>(), It.IsAny<IEnumerable<(Guid, string)>?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<TokenOrganization?>()))
            .Returns("access-token");
        _jwt.Setup(s => s.GenerateRefreshToken()).Returns(() => $"random-{++_random}");
        _jwt.Setup(s => s.GetTokenId(It.IsAny<string>())).Returns("jti");

        _tokens.Seed(LiveToken(First));
    }

    private RefreshTokenEntity LiveToken(string token, Guid? applicationId = null) => TestHelpers.CreateRefreshToken(
        userId: _user.Id, tokenHash: StoredForm(token), expiresAt: DateTime.UtcNow.AddDays(7),
        sessionId: _sessionId, applicationId: applicationId);

    private string StoredForm(string token) => _hasher.Hash(CredentialPurpose.RefreshToken, token);

    /// <summary>The row of <paramref name="token"/>, whichever key it was stored under.</summary>
    private RefreshTokenEntity Row(string token)
    {
        var candidates = _hasher.Candidates(CredentialPurpose.RefreshToken, token);
        return _tokens.Rows.Single(row => candidates.Contains(row.TokenHash));
    }

    private Task<ErrorOr<TokenResponse>> Renew(string token, Guid? id) => new RefreshTokenCommandHandler(
            _users.Object, _tokens, _claims.Object, TestHelpers.CreatePlatformMfaPolicy(), _applications.Object,
            _access.Object, _jwt.Object, _hasher, _sessions.Object, _revocation.Object, Mock.Of<IIdpSessionReader>(),
            Mock.Of<IClientAuthenticator>(), Mock.Of<IPublisher>(), TestHelpers.CreateOptions(_settings),
            TestHelpers.CreateOptions(new IdentityProviderSettings()), _log)
        .Handle(
            new RefreshTokenCommand(token, "127.0.0.1", "agent", ReplayGraceEligible: true, RenewalId: id),
            CancellationToken.None);

    private async Task<string> RenewedToken(string token, Guid? id)
    {
        var result = await Renew(token, id);
        result.IsError.Should().BeFalse("{0}", result.IsError ? result.FirstError.Code : "");
        return result.Value.RefreshToken!;
    }

    /// <summary>Moves the moment a spent token was rotated back by <paramref name="ago"/>.</summary>
    private void SpentLongAgo(string token, TimeSpan ago)
    {
        var row = Row(token);
        row.IsRevoked.Should().BeTrue("the token must be spent already");
        _tokens.Seed(TestHelpers.CreateRefreshToken(
            id: row.Id, userId: row.UserId, tokenHash: row.TokenHash, jwtId: row.JwtId,
            applicationId: row.ApplicationId, createdAt: row.CreatedAt, expiresAt: row.ExpiresAt,
            revokedAt: DateTime.UtcNow - ago, revokedBy: row.RevokedBy, reasonRevoked: row.ReasonRevoked,
            replacedByTokenHash: row.ReplacedByTokenHash, sessionId: row.SessionId));
    }

    private void NothingWasTakenForTheft() =>
        _revocation.Verify(
            r => r.RevokeAllCredentialsAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never());

    private void TheAccountWasSignedOutEverywhere() =>
        _revocation.Verify(
            r => r.RevokeAllCredentialsAsync(_user.Id, null, TokenRevocationReasons.RefreshTokenReuse, It.IsAny<CancellationToken>()),
            Times.Once());

    // ---------------------------------------------------------- the same renewal

    [Theory]
    [InlineData(1, 0)]
    [InlineData(5, 0)]
    [InlineData(1, 180)] // minutes: long after the replay window
    [InlineData(5, 180)]
    public async Task TheSameRenewalAskedAgain_GetsTheSameToken_HoweverOftenAndHoweverLate(int times, int minutesLater)
    {
        var answered = await RenewedToken(First, _id);
        SpentLongAgo(First, TimeSpan.FromMinutes(minutesLater));

        for (var i = 0; i < times; i++)
        {
            (await RenewedToken(First, _id)).Should().Be(answered);
        }

        _tokens.Rows.Should().HaveCount(2, "asking again rotates nothing and stores nothing");
        Row(answered).IsRevoked.Should().BeFalse();
        NothingWasTakenForTheft();
        (await RenewedToken(answered, Guid.NewGuid())).Should().NotBe(answered, "the chain goes on from that token");
    }

    [Fact]
    public async Task TheAnswerToARenewalAskedAgain_LivesNoLongerThanTheTokenItGives()
    {
        var answered = await RenewedToken(First, _id);
        var row = Row(answered);
        _tokens.Seed(TestHelpers.CreateRefreshToken(
            id: row.Id, userId: row.UserId, tokenHash: row.TokenHash, sessionId: row.SessionId,
            expiresAt: DateTime.UtcNow.AddHours(1)));

        var again = await Renew(First, _id);

        again.Value.RefreshExpiresIn.Should().BeInRange(3500, 3600, "the cookie must not outlive the token in it");
        _sessions.Verify(r => r.TouchOnRefreshAsync(
            _sessionId, _user.Id, It.IsAny<DateTime>(), It.Is<DateTime>(at => at < DateTime.UtcNow.AddHours(2)),
            It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task TheSameRenewalTwiceAtOneInstant_GivesBothTheSameToken()
    {
        var other = "";
        _duringTheMint = async () => other = await RenewedToken(First, _id);

        var answered = await RenewedToken(First, _id);

        other.Should().NotBeEmpty("the other request must have run in between");
        answered.Should().Be(other);
        _tokens.Rows.Should().HaveCount(2, "one rotation, and no sibling");
        NothingWasTakenForTheft();
    }

    [Fact]
    public async Task TheSameRenewalTwice_BothLosingToAnotherOne_GetsATokenEach()
    {
        // Deliberate break, verified red: the derived token for a sibling, which the table refuses the second time.
        string? winner = null, second = null;
        _duringTheMint = async () =>
        {
            _duringTheMint = async () => winner = await RenewedToken(First, Guid.NewGuid());
            second = await RenewedToken(First, _id);
        };

        var first = await RenewedToken(First, _id);

        string?[] answers = [winner, second, first];
        answers.Should().NotContainNulls("each request must have run inside the one before it").And.OnlyHaveUniqueItems();
        NothingWasTakenForTheft();
        foreach (var answer in answers)
        {
            (await RenewedToken(answer!, Guid.NewGuid())).Should().NotBe(answer, "each of them goes on");
        }
    }

    [Fact]
    public async Task ARenewalAskedAgain_IsLogged_WithoutItsIdOrAToken()
    {
        var answered = await RenewedToken(First, _id);
        await RenewedToken(First, _id);

        var line = _log.Entries.Should().ContainSingle(e => e.Message.StartsWith("RefreshToken.RenewalAskedAgain")).Subject;
        line.Values.Append(line.Message).Should().AllSatisfy(text => text.Should()
            .NotContain(_id.ToString("D")).And.NotContain(_id.ToString("N"))
            .And.NotContain(answered).And.NotContain(StoredForm(answered))
            .And.NotMatchRegex($@"\b{First}\b").And.NotContain(StoredForm(First)));
    }

    [Fact]
    public async Task ARenewalAskedAgainAfterARotationOfTheKeys_GetsTheSameToken()
    {
        var answered = await RenewedToken(First, _id);
        _hasher = TestCredentialHashers.Over(
            KeyringTestRings.Rotated(), new FixedTimeProvider(KeyringTestRings.Cutover.AddMinutes(1)));

        (await RenewedToken(First, _id)).Should().Be(answered);

        // And a renewal answered under the new key is found under it.
        var second = Guid.NewGuid();
        var next = await RenewedToken(answered, second);
        (await RenewedToken(answered, second)).Should().Be(next);
        NothingWasTakenForTheft();
    }

    [Fact]
    public async Task RotationSwitchedOffInBetween_StillGivesTheSameToken()
    {
        var answered = await RenewedToken(First, _id);
        _settings.RotateRefreshTokens = false;

        (await RenewedToken(First, _id)).Should().Be(answered);
    }

    [Fact]
    public async Task TheDerivedToken_HasTheFormOfEveryRefreshToken_AndBelongsToThatTokenAndThatId()
    {
        _tokens.Seed(LiveToken("another"));

        var answered = await RenewedToken(First, _id);

        answered.Should().MatchRegex("^[0-9a-f]{64}$");
        (await RenewedToken("another", _id)).Should().NotBe(answered);
        answered.Should().NotBe(Convert.ToHexStringLower(Convert.FromBase64String(StoredForm(First))),
            "nothing the table holds gives the token");
    }

    // ---------------------------------------------------------- everything else, as before

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherIdOrNone_InsideTheWindow_IsAnsweredOnce_WithANewToken(bool named)
    {
        var answered = await RenewedToken(First, _id);
        Guid? other = named ? Guid.NewGuid() : null;

        (await RenewedToken(First, other)).Should().Be("random-1");

        Row(answered).IsRevoked.Should().BeTrue("the window's answer spends the replacement");
        Row(answered).ReplacedByTokenHash.Should().BeNull();
        NothingWasTakenForTheft();
        (await Renew(First, other)).FirstError.Code.Should().Be(AuthErrors.TokenRevoked.Code, "once, as before");
        TheAccountWasSignedOutEverywhere();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherIdOrNone_AfterTheWindow_IsReuse(bool named)
    {
        await RenewedToken(First, _id);
        SpentLongAgo(First, LongAfterTheWindow);

        var result = await Renew(First, named ? Guid.NewGuid() : null);

        result.FirstError.Code.Should().Be(AuthErrors.TokenRevoked.Code);
        TheAccountWasSignedOutEverywhere();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATokenSpentWithoutAName_IsNeverTakenForANamedRenewal(bool longAgo)
    {
        (await RenewedToken(First, null)).Should().Be("random-1");
        if (longAgo)
        {
            SpentLongAgo(First, LongAfterTheWindow);
        }

        var result = await Renew(First, _id);

        if (longAgo)
        {
            result.FirstError.Code.Should().Be(AuthErrors.TokenRevoked.Code);
        }
        else
        {
            result.Value.RefreshToken.Should().Be("random-2");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReplacementThatWasUsed_IsGivenToNobodyAgain(bool longAgo)
    {
        var answered = await RenewedToken(First, _id);
        await RenewedToken(answered, Guid.NewGuid());
        if (longAgo)
        {
            SpentLongAgo(First, LongAfterTheWindow);
        }

        var result = await Renew(First, _id);

        result.FirstError.Code.Should().Be(AuthErrors.TokenRevoked.Code, "somebody else holds the token before it");
        TheAccountWasSignedOutEverywhere();
    }

    [Fact]
    public async Task ASessionThatWasSignedOut_IsOver_ForTheSameRenewalToo()
    {
        await RenewedToken(First, _id);
        _tokens.EndedSessions.Add(_sessionId);
        await _tokens.RevokeBySessionIdAsync(_sessionId, _user.Id, "User logout", CancellationToken.None);

        (await Renew(First, _id)).FirstError.Code.Should().Be(AuthErrors.RefreshTokenRevoked.Code);

        NothingWasTakenForTheft();
    }

    [Fact]
    public async Task ASessionWhoseRowEnded_GivesNothing_EvenWithTheReplacementStillLive()
    {
        var answered = await RenewedToken(First, _id);
        _tokens.EndedSessions.Add(_sessionId);

        (await Renew(First, _id)).FirstError.Code.Should().Be(AuthErrors.RefreshTokenRevoked.Code);

        Row(answered).IsRevoked.Should().BeTrue("what is left of an ended session is revoked");
        NothingWasTakenForTheft();
    }

    [Fact]
    public async Task ALockedAccount_IsRefused_ForTheSameRenewalToo()
    {
        await RenewedToken(First, _id);
        _users.Setup(r => r.GetByIdAsync(_user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUser(id: _user.Id, status: UserStatus.Inactive));

        (await Renew(First, _id)).FirstError.Code.Should().Be(UserErrors.AccountLocked.Code);
    }

    [Fact]
    public async Task AnApplicationsToken_NeverTakesThisWay()
    {
        var application = TestHelpers.CreateApplication(isActive: true);
        _applications.Setup(r => r.GetByIdAsync(application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(application);
        _tokens.Seed(LiveToken("app", application.Id));

        (await RenewedToken("app", _id)).Should().Be("random-1", "its token is not derived");
        (await Renew("app", _id)).FirstError.Code.Should().Be(AuthErrors.TokenRevoked.Code);
    }
}
