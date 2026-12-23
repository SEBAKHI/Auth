using System.Security.Cryptography;
using System.Text;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Authentication.Login;
using Auth.Application.Features.Authentication.TokenExchange;
using Auth.Application.Features.Authentication.VerifyTwoFactorLogin;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.StartedActs;

/// <summary>
/// OI-341 T14: a sign-in whose caller leaves is either not there or there whole. The three sign-ins that stop with
/// their caller run through their own handler and the real <see cref="LoginResponseBuilder"/>. One who leaves before
/// its first write leaves no session and no token. From that write on, every step (the session, the limit, the
/// history, the device, the audit event, the code's own record) gets a token that nobody can cancel.
/// </summary>
/// <remarks>
/// Deliberate breaks, verified red: the caller's token kept for one write after the first; kept for the event of a
/// sign-in; kept for the code's record; the look at the token before the first write dropped.
/// </remarks>
public sealed class SavedSignInTests : IDisposable
{
    /// <summary>The sign-ins behind the actions that stop with their caller.</summary>
    public enum Door
    {
        Password,
        SecondStep,
        CodeExchange,
    }

    private const string Secret = "presented-secret";
    private const string StoredHash = "stored-hash";
    private const string RedirectUri = "https://app.example.com/callback";

    private readonly CancellationTokenSource _caller = new();
    private readonly User _user = TestHelpers.CreateUser(email: "user@example.com");

    // Everything the builder and the handlers write to once the sign-in is being saved.
    private readonly Mock<IIdpSessionRepository> _idpSessions = new();
    private readonly Mock<IRefreshTokenRepository> _refreshTokens = new();
    private readonly Mock<IUserSessionRepository> _sessions = new();
    private readonly Mock<ICredentialRevocationService> _revocation = new();
    private readonly Mock<IAccountLockout> _lockout = new();
    private readonly Mock<ILoginAttemptRepository> _attempts = new();
    private readonly Mock<IUserKnownDeviceRepository> _devices = new();
    private readonly Mock<IPublisher> _publisher = new();
    private readonly Mock<IDomainEventDispatcher> _dispatcher = new();
    private readonly Mock<IAuthorizationCodeRepository> _codes = new();

    private readonly Mock<ITokenClaimsResolver> _claims = new();

    public SavedSignInTests()
    {
        _claims.Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TokenClaims([], [], []));
        _revocation.Setup(r => r.EnforceConcurrentSessionLimitAsync(
                It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([TestHelpers.CreateUserSession(userId: _user.Id)]);
    }

    public void Dispose() => _caller.Dispose();

    /// <summary>The caller leaves when the last read before the first write answers.</summary>
    [Theory]
    [InlineData(Door.Password)]
    [InlineData(Door.SecondStep)]
    [InlineData(Door.CodeExchange)]
    public async Task ACallerWhoLeavesBeforeTheFirstWrite_LeavesNothingBehind(Door door)
    {
        _claims.Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback(_caller.Cancel)
            .ReturnsAsync(new TokenClaims([], [], []));

        await FluentActions.Awaiting(() => SignInAsync(door)).Should().ThrowAsync<OperationCanceledException>();

        Written().Should().BeEmpty();
    }

    /// <summary>The caller leaves while the first row is being written.</summary>
    [Theory]
    [InlineData(Door.Password, "IIdpSessionRepository.CreateAsync")]
    [InlineData(Door.SecondStep, "IIdpSessionRepository.CreateAsync")]
    [InlineData(Door.CodeExchange, "IRefreshTokenRepository.CreateAsync")]
    public async Task ACallerWhoLeavesDuringTheFirstWrite_IsSignedInAndRecordedWhole(Door door, string first)
    {
        _idpSessions.Setup(r => r.CreateAsync(It.IsAny<IdpSession>(), It.IsAny<CancellationToken>()))
            .Callback(_caller.Cancel).ReturnsAsync((IdpSession session, CancellationToken _) => session);
        _refreshTokens.Setup(r => r.CreateAsync(It.IsAny<RefreshToken>(), It.IsAny<CancellationToken>()))
            .Callback(_caller.Cancel).ReturnsAsync((RefreshToken token, CancellationToken _) => token);

        (await SignInAsync(door)).Should().BeFalse("the sign-in is saved, so it succeeded");

        var written = Written();
        written.Select(write => write.Name).Should().Contain(first).And.Contain(
        [
            "IRefreshTokenRepository.CreateAsync",
            "IUserSessionRepository.CreateAsync",
            "ICredentialRevocationService.EnforceConcurrentSessionLimitAsync",
            "IPublisher.Publish",
            "IAccountLockout.RecordSignInAsync",
            door == Door.SecondStep ? "ILoginAttemptRepository.ResolveTwoFactorCeremonyAsync" : "ILoginAttemptRepository.CreateAsync",
            "IUserKnownDeviceRepository.UpsertAsync",
            door == Door.CodeExchange ? "IAuthorizationCodeRepository.RecordIssuedSessionAsync" : "IDomainEventDispatcher.DispatchEventsAsync",
        ]);
        written.Where(write => write.Token.CanBeCanceled).Select(write => write.Name).Should().BeEmpty(
            "a step that can still be cancelled is a part of the sign-in that may be missing");
    }

    /// <summary>What the sign-in did to its stores, with the token each call was given. Reading the code is not a write.</summary>
    private List<(string Name, CancellationToken Token)> Written() =>
        new (string Port, IInvocationList Calls)[]
        {
            (nameof(IIdpSessionRepository), _idpSessions.Invocations),
            (nameof(IRefreshTokenRepository), _refreshTokens.Invocations),
            (nameof(IUserSessionRepository), _sessions.Invocations),
            (nameof(ICredentialRevocationService), _revocation.Invocations),
            (nameof(IAccountLockout), _lockout.Invocations),
            (nameof(ILoginAttemptRepository), _attempts.Invocations),
            (nameof(IUserKnownDeviceRepository), _devices.Invocations),
            (nameof(IPublisher), _publisher.Invocations),
            (nameof(IDomainEventDispatcher), _dispatcher.Invocations),
            (nameof(IAuthorizationCodeRepository), _codes.Invocations),
        }
        .SelectMany(port => port.Calls
            .Where(call => call.Method.Name != nameof(IAuthorizationCodeRepository.ConsumeByCodeHashAsync))
            .Select(call => ($"{port.Port}.{call.Method.Name}", call.Arguments.OfType<CancellationToken>().Single())))
        .ToList();

    /// <summary>Signs the person in by the door, on the caller's token. Whether it was refused.</summary>
    private async Task<bool> SignInAsync(Door door) => door switch
    {
        Door.Password => (await PasswordDoor().Handle(
            new LoginCommand(_user.Email, Secret, "203.0.113.10", "TestAgent/1.0", "device"), _caller.Token)).IsError,
        Door.SecondStep => (await SecondStep().Handle(
            new VerifyTwoFactorLoginCommand(Secret, "123456", false, "203.0.113.10", "TestAgent/1.0"), _caller.Token)).IsError,
        _ => (await Exchange().Handle(
            new ExchangeAuthorizationCodeCommand(Secret, RedirectUri, "CRM", new string('v', 43), "203.0.113.10", "TestAgent/1.0"),
            _caller.Token)).IsError,
    };

    private LoginResponseBuilder Builder()
    {
        var jwt = new Mock<IJwtTokenService>();
        jwt.Setup(s => s.GenerateAccessToken(
                It.IsAny<User>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IEnumerable<string>>(),
                It.IsAny<AccessTokenAuthentication>(), It.IsAny<Guid>(), It.IsAny<IEnumerable<(Guid OrganizationId, string Code)>?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<TokenOrganization?>()))
            .Returns("access-token");
        jwt.Setup(s => s.GenerateRefreshToken()).Returns("refresh-token");
        jwt.Setup(s => s.GetTokenId(It.IsAny<string>())).Returns(Guid.NewGuid().ToString());
        var hasher = new FakeCredentialHasher();
        hasher.MapAll(_ => "hash");

        return new LoginResponseBuilder(
            _claims.Object, TestHelpers.CreatePlatformMfaPolicy(), jwt.Object, hasher, _refreshTokens.Object, _lockout.Object,
            _attempts.Object, _sessions.Object, _idpSessions.Object, _devices.Object, Mock.Of<IGeoIpLookup>(), _revocation.Object,
            _publisher.Object,
            TestHelpers.CreateOptions(new JwtSettings { Issuer = "test", AccessTokenLifetimeMinutes = 15, RefreshTokenLifetimeDays = 7 }),
            TestHelpers.CreateOptions(new IdentityProviderSettings()),
            TestHelpers.CreateOptions(new NotificationSettings()),
            TestHelpers.CreateOptions(new SessionSettings { MaxConcurrentSessions = 3, TerminateOldestOnMax = true }),
            TimeProvider.System, TestHelpers.BrowserSignIn(), TestHelpers.ClientAddress(), NullLogger<LoginResponseBuilder>.Instance);
    }

    private LoginCommandHandler PasswordDoor()
    {
        var users = new Mock<IUserRepository>();
        users.Setup(r => r.GetByEmailAsync(_user.Email, It.IsAny<CancellationToken>())).ReturnsAsync(_user);
        users.Setup(r => r.GetLockStateAsync(_user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccountLockState(UserStatus.Active, 0, null));
        var passwords = new Mock<IPasswordHasher>();
        passwords.Setup(h => h.VerifyPassword(Secret, _user.PasswordHash!)).Returns(true);
        var settings = TestHelpers.CreatePasswordSettings();
        var refusals = Mock.Of<ILoginAttemptRepository>();

        return new LoginCommandHandler(
            users.Object, refusals, Mock.Of<IAccountDeletionRequestRepository>(), passwords.Object, Builder(),
            Mock.Of<ITwoFactorChallengeService>(), _dispatcher.Object,
            TestHelpers.CreatePasswordDoor(users.Object, refusals, passwords.Object, settings),
            TestHelpers.PasskeyOnlyAdministratorRuleOff(), new SignInAllowanceSpy(), TestHelpers.CreateOptions(settings),
            NullLogger<LoginCommandHandler>.Instance);
    }

    private VerifyTwoFactorLoginCommandHandler SecondStep()
    {
        var hasher = new FakeCredentialHasher();
        hasher.Map(Secret, StoredHash);
        var challenge = new TwoFactorChallenge(
            Guid.NewGuid(), _user.Id, StoredHash, "203.0.113.10", DateTime.UtcNow.AddMinutes(5), usedAt: null, attemptCount: 0, DateTime.UtcNow);
        var challenges = new Mock<ITwoFactorChallengeRepository>();
        challenges.Setup(r => r.GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf(StoredHash), It.IsAny<CancellationToken>())).ReturnsAsync(challenge);
        challenges.Setup(r => r.TryReserveAttemptAsync(challenge.Id, TwoFactorChallenge.MaxAttempts, It.IsAny<CancellationToken>())).ReturnsAsync(1);
        var factors = new Mock<ITwoFactorStateStore>();
        factors.Setup(s => s.GetSnapshotAsync(_user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwoFactorSnapshot(_user.Id, "protected", null, isEnabled: true, failedAttempts: 0, null));
        factors.Setup(s => s.TryReserveAttemptAsync(_user.Id, It.IsAny<int?>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);
        factors.Setup(s => s.TryCommitLoginAsync(challenge.Id, _user.Id, It.IsAny<SecondFactorProof>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(LoginCommitOutcome.Committed);
        var protector = new Mock<ITwoFactorSecretProtector>();
        protector.Setup(p => p.UnprotectAsync(_user.Id, "protected", It.IsAny<CancellationToken>())).ReturnsAsync("PLAIN");
        var totp = new Mock<ITotpService>();
        totp.Setup(s => s.ValidateCode("PLAIN", "123456")).Returns(59_313_872);
        var users = new Mock<IUserRepository>();
        users.Setup(r => r.GetByIdAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_user);

        return new VerifyTwoFactorLoginCommandHandler(
            challenges.Object,
            new SecondFactorVerifier(
                factors.Object, [new TotpProofStrategy(totp.Object, protector.Object)], TestHelpers.CreateSecondFactorLockout()),
            factors.Object, users.Object, Mock.Of<ILoginAttemptRepository>(), hasher, Builder(), _dispatcher.Object,
            TestHelpers.PasskeyOnlyAdministratorRuleOff(), new SignInAllowanceSpy(), NullLogger<VerifyTwoFactorLoginCommandHandler>.Instance);
    }

    private ExchangeAuthorizationCodeCommandHandler Exchange()
    {
        var hasher = new FakeCredentialHasher();
        hasher.Map(Secret, StoredHash);
        var application = TestHelpers.CreateApplication(code: "CRM");
        var applications = new Mock<IApplicationRepository>();
        applications.Setup(r => r.GetByCodeAsync("CRM", It.IsAny<CancellationToken>())).ReturnsAsync(application);
        var access = new Mock<IApplicationAccessRepository>();
        access.Setup(r => r.IsUserEntitledAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var users = new Mock<IUserRepository>();
        users.Setup(r => r.GetByIdAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_user);
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(new string('v', 43))))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        _codes.Setup(r => r.ConsumeByCodeHashAsync(FakeCredentialHasher.CandidatesOf(StoredHash), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AuthorizationCode.Create(
                application.Id, _user.Id, StoredHash, RedirectUri, challenge, TimeSpan.FromSeconds(60), "203.0.113.10", ScopeSet.OpenIdOnly));

        return new ExchangeAuthorizationCodeCommandHandler(
            _codes.Object, applications.Object, access.Object, users.Object, Mock.Of<IIdpSessionRepository>(), hasher, Builder(),
            Mock.Of<ICredentialRevocationService>(), Mock.Of<IClientAuthenticator>(), Mock.Of<IDefaultMemberRoleGranter>(),
            TestAppMfa.Settings(), NullLogger<ExchangeAuthorizationCodeCommandHandler>.Instance);
    }
}
