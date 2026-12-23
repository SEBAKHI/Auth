using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// OI-114: a sign-in whose account changed after its proof (T5), or whose session could not be written (T3), leaves
/// nothing of itself: no session, no token, no sign-in event. What the database is asked:
/// <see cref="SignInBirthSqlTests"/>.
/// </summary>
/// <remarks>
/// Deliberate breaks, each verified red: a door that says the sign-in happened before it looks at the answer; the
/// second step's account read after its code was spent.
/// </remarks>
public sealed class RefusedSignInTests
{
    private readonly User _user = TestHelpers.CreateUser(email: "user@example.com", passwordChangedAt: new DateTime(2026, 11, 3, 9, 15, 27, DateTimeKind.Utc));
    private readonly Mock<IUserSessionRepository> _sessions = new();
    private readonly Mock<IIdpSessionRepository> _idpSessions = new();
    private readonly Mock<ICredentialRevocationService> _revocation = new();
    private readonly Mock<IAccountLockout> _lockout = new(MockBehavior.Strict);
    private readonly Mock<ILoginAttemptRepository> _attempts = new();
    private readonly Mock<IUserKnownDeviceRepository> _devices = new(MockBehavior.Strict);
    private readonly Mock<IPublisher> _publisher = new(MockBehavior.Strict);
    private readonly Mock<ITwoFactorChallengeRepository> _challenges = new();
    private IdpSession? _minted;

    public RefusedSignInTests()
    {
        _idpSessions.Setup(r => r.CreateAsync(It.IsAny<IdpSession>(), It.IsAny<CancellationToken>()))
            .Callback((IdpSession session, CancellationToken _) => _minted = session)
            .ReturnsAsync((IdpSession session, CancellationToken _) => session);
    }

    /// <summary>Its own history says a wrong password was refused; the account's lock never counts it.</summary>
    [Fact]
    public async Task ASignInWhosePasswordWasReplaced_IsAnInvalidCredential_AndLeavesNothing()
    {
        _sessions.RefusesSignIns(UserErrors.InvalidCredentials);

        var result = await SignInAsync();

        result.FirstError.Should().Be(UserErrors.InvalidCredentials);
        _attempts.Verify(r => r.CreateAsync(
            It.Is<LoginAttempt>(a => !a.IsSuccess && a.UserId == _user.Id && a.FailureReason == LoginFailureReasons.InvalidPassword),
            It.IsAny<CancellationToken>()), Times.Once);
        _attempts.VerifyNoOtherCalls();
        TheMintedIdpSessionEnded();
    }

    /// <summary>After a second step the refusal settles the row that step opened: one sign-in, one row.</summary>
    [Fact]
    public async Task AfterASecondStep_TheRefusalSettlesItsOpenRow()
    {
        var challengeId = Guid.NewGuid();
        _sessions.RefusesSignIns(UserErrors.InvalidCredentials);

        (await SignInAsync(challengeId)).FirstError.Should().Be(UserErrors.InvalidCredentials);

        _attempts.Verify(r => r.ResolveTwoFactorCeremonyAsync(
            challengeId, false, LoginFailureReasons.InvalidPassword, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        _attempts.VerifyNoOtherCalls();
    }

    /// <summary>T3: the row and its token could not be written, so nobody is signed in, and nothing says they were.</summary>
    [Fact]
    public async Task ASessionThatCannotBeWritten_FailsTheSignIn_AndLeavesNothing()
    {
        _sessions
            .Setup(r => r.CreateWithFirstTokenAsync(
                It.IsAny<UserSession>(), It.IsAny<RefreshToken>(), It.IsAny<SignInPremise>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());

        await FluentActions.Awaiting(() => SignInAsync()).Should().ThrowAsync<TimeoutException>();

        _attempts.VerifyNoOtherCalls();
        TheMintedIdpSessionEnded();
    }

    /// <summary>What is asked again is what this sign-in proved, and when the password had changed as it read the account.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThePremise_IsWhatTheSignInReadAndProved(bool passwordProven)
    {
        _sessions.RefusesSignIns(UserErrors.InvalidCredentials);

        await SignInAsync(passwordProven: passwordProven);

        _sessions.Verify(r => r.CreateWithFirstTokenAsync(
            It.Is<UserSession>(s => s.UserId == _user.Id),
            It.Is<RefreshToken>(t => t.UserId == _user.Id && t.SessionId != null),
            SignInPremise.Of(passwordProven, _user.PasswordChangedAt), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// T5: no second step opens on a password that was replaced. No row waits for a code, and no code is sent (the sender
    /// here answers nothing).
    /// </summary>
    [Fact]
    public async Task ASecondStepOnAReplacedPassword_DoesNotOpen_AndSendsNothing()
    {
        _challenges
            .Setup(r => r.OpenSignInStepAsync(It.IsAny<TwoFactorChallenge>(), It.IsAny<SignInPremise>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserErrors.InvalidCredentials);

        var opened = await Challenges().CreateChallengeAsync(
            _user, "203.0.113.10", "TestAgent/1.0", AuthenticationMethods.Password, CancellationToken.None);

        opened.FirstError.Should().Be(UserErrors.InvalidCredentials);
        _challenges.Verify(r => r.OpenSignInStepAsync(
            It.IsAny<TwoFactorChallenge>(), SignInPremise.Of(passwordProven: true, _user.PasswordChangedAt), It.IsAny<CancellationToken>()), Times.Once);
        _attempts.Verify(r => r.CreateAsync(
            It.Is<LoginAttempt>(a => !a.IsSuccess && a.TwoFactorChallengeId == null && a.FailureReason == LoginFailureReasons.InvalidPassword),
            It.IsAny<CancellationToken>()), Times.Once);
        _attempts.VerifyNoOtherCalls();
    }

    /// <summary>T5: the doors a session is born at. A refusal leaves each of them before anything says the person signed in.</summary>
    [Theory]
    [InlineData("LoginCommandHandler.cs")]
    [InlineData("ExternalLoginCommandHandler.cs")]
    [InlineData("SignInWithEmailCodeCommandHandler.cs")]
    [InlineData("VerifyEmailCommandHandler.cs")]
    [InlineData("VerifyTwoFactorLoginCommandHandler.cs")]
    [InlineData("VerifyPasskeyAssertionCommandHandler.cs")]
    [InlineData("CompleteRegistrationCommandHandler.cs")]
    [InlineData("ExchangeAuthorizationCodeCommandHandler.cs")]
    [InlineData("AccountDeletionRecoverer.cs")]
    public void EveryDoor_AnswersTheRefusal_BeforeItSaysTheSignInHappened(string door)
    {
        var source = Source(door);
        var after = source[source.IndexOf("_loginResponseBuilder.BuildAsync(", StringComparison.Ordinal)..];
        if (door == "AccountDeletionRecoverer.cs")
        {
            // It hands the builder's own answer on, and says nothing itself.
            source.Should().Contain("return await _loginResponseBuilder.BuildAsync(");
            return;
        }

        var refused = after.IndexOf(".IsError)", StringComparison.Ordinal);
        refused.Should().BePositive();
        after.IndexOf("return", refused, StringComparison.Ordinal).Should().BePositive();
        foreach (var saying in new[] { "Dispatch", ".Publish(", "RecordIssuedSessionAsync(" })
        {
            var at = after.IndexOf(saying, StringComparison.Ordinal);
            (at < 0 || at > refused).Should().BeTrue("{0} comes only after the refusal has left", saying);
        }
    }

    /// <summary>
    /// The second step reads the account before it spends the step. A password change ends the open steps, so one that
    /// came after that read either ended this step or is seen at the birth: none falls between the two.
    /// </summary>
    [Fact]
    public void TheSecondStep_ReadsTheAccountOnce_BeforeItSpendsTheStep()
    {
        var source = Source("VerifyTwoFactorLoginCommandHandler.cs");

        var read = source.IndexOf("_userRepository.GetByIdAsync(", StringComparison.Ordinal);
        read.Should().BePositive().And.Be(source.LastIndexOf("_userRepository.", StringComparison.Ordinal));
        source.IndexOf("TryCommitLoginAsync(", StringComparison.Ordinal).Should().BeGreaterThan(read);
    }

    private static string Source(string file) =>
        ApiSourceScan.ProductionSources().Single(source => Path.GetFileName(source.File) == file).Source;

    /// <summary>The browser's own session was minted for a sign-in that did not happen; nobody received its cookie.</summary>
    private void TheMintedIdpSessionEnded() =>
        _revocation.Verify(r => r.RevokeIdpSessionByIdAsync(_minted!.Id, CancellationToken.None), Times.Once);

    private Task<ErrorOr<LoginResponse>> SignInAsync(Guid? challengeId = null, bool passwordProven = true)
    {
        var claims = new Mock<ITokenClaimsResolver>();
        claims.Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TokenClaims([], [], []));
        return new LoginResponseBuilder(
                claims.Object, TestHelpers.CreatePlatformMfaPolicy(), Tokens(), Hasher(), _lockout.Object,
                _attempts.Object, _sessions.Object, _idpSessions.Object, _devices.Object, Mock.Of<IGeoIpLookup>(), _revocation.Object,
                _publisher.Object,
                TestHelpers.CreateOptions(new JwtSettings { Issuer = "test", AccessTokenLifetimeMinutes = 15, RefreshTokenLifetimeDays = 7 }),
                TestHelpers.CreateOptions(new IdentityProviderSettings()),
                TestHelpers.CreateOptions(new NotificationSettings()),
                TestHelpers.CreateOptions(new SessionSettings()),
                TimeProvider.System, TestHelpers.BrowserSignIn(), TestHelpers.ClientAddress(), NullLogger<LoginResponseBuilder>.Instance)
            .BuildAsync(
                _user, "203.0.113.10", "TestAgent/1.0", deviceId: null, AuthenticationMethods.Password, passwordProven,
                CancellationToken.None, twoFactorChallengeId: challengeId);
    }

    private TwoFactorChallengeService Challenges() => new(
        _challenges.Object, _attempts.Object, Tokens(), Hasher(), Mock.Of<ITwoFactorStateStore>(MockBehavior.Strict),
        TestHelpers.CreateOptions(new EmailSettings()), Mock.Of<IEmailCodeSender>(MockBehavior.Strict),
        TestHelpers.CreateSecondFactorLockout(), NullLogger<TwoFactorChallengeService>.Instance);

    private static FakeCredentialHasher Hasher()
    {
        var hasher = new FakeCredentialHasher();
        hasher.MapAll(_ => "hash");
        return hasher;
    }

    private static IJwtTokenService Tokens()
    {
        var jwt = new Mock<IJwtTokenService>();
        jwt.Setup(s => s.GenerateAccessToken(
                It.IsAny<User>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IEnumerable<string>>(),
                It.IsAny<AccessTokenAuthentication>(), It.IsAny<Guid>(), It.IsAny<IEnumerable<(Guid OrganizationId, string Code)>?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<TokenOrganization?>()))
            .Returns("access-token");
        jwt.Setup(s => s.GenerateRefreshToken()).Returns("refresh-token");
        jwt.Setup(s => s.GetTokenId(It.IsAny<string>())).Returns(Guid.NewGuid().ToString());
        return jwt.Object;
    }
}
