using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// OI-318: a platform sign-in to an account that owes a new password gets a ticket and nothing else. Every
/// first-party exit ends in this builder, so what is shown here holds for all of them.
/// </summary>
/// <remarks>Deliberate break, verified red: the hold taken out of <c>BuildAsync</c>.</remarks>
public sealed class LoginResponseBuilderNewPasswordHoldTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 9, 14, 30, TimeSpan.Zero);
    private static readonly AuthenticationMethods Methods = AuthenticationMethods.Password.With(AuthenticationMethods.Totp);

    private readonly ICredentialHasher _keys = TestCredentialHashers.SingleKey();
    private readonly Mock<IJwtTokenService> _jwt = new();
    private readonly Mock<IUserSessionRepository> _sessions = new();
    private readonly Mock<IIdpSessionRepository> _idpSessions = new();
    private readonly Mock<ILoginAttemptRepository> _attempts = new();
    private readonly Mock<IAccountLockout> _lockout = new();
    private readonly Mock<IUserKnownDeviceRepository> _devices = new();
    private readonly Mock<IPublisher> _publisher = new();

    public LoginResponseBuilderNewPasswordHoldTests()
    {
        _sessions.WritesSignIns();
        _idpSessions.Setup(r => r.CreateAsync(It.IsAny<IdpSession>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdpSession row, CancellationToken _) => row);
        _jwt.Setup(s => s.GenerateAccessToken(
                It.IsAny<User>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IEnumerable<string>>(),
                It.IsAny<AccessTokenAuthentication>(), It.IsAny<Guid?>(),
                It.IsAny<IEnumerable<(Guid OrganizationId, string Code)>?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<TokenOrganization?>()))
            .Returns("access-token");
        _jwt.Setup(s => s.GenerateRefreshToken()).Returns("refresh-token");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAccountThatOwesANewPassword_GetsATicketAndNothingElse(bool staySignedIn)
    {
        var user = Owing();
        user.RecordSuccessfulLogin(Methods, "203.0.113.10", "agent");

        var result = await SignInAsync(user, persistent: staySignedIn);

        var ticket = PasswordChangeTicket.Read(result.Value.PasswordChangeTicket!, _keys, Now.UtcDateTime);
        ticket.Should().Be(new PasswordChangeTicket(user.Id, user.PasswordChangedAt, Methods, staySignedIn, Now.UtcDateTime));
        result.Value.Should().BeEquivalentTo(new LoginResponse
        {
            RequiresPasswordChange = true,
            PasswordChangeTicket = result.Value.PasswordChangeTicket
        }, "nothing in the answer opens anything");
        user.DomainEvents.Should().BeEmpty("nobody signed in, so nothing left pending may say so");
        NothingWasIssued();
    }

    [Fact]
    public async Task TheHeldSignIn_IsOneLineInTheHistory_WithItsReason()
    {
        var user = Owing();

        await SignInAsync(user);

        _attempts.Verify(r => r.CreateAsync(
            It.Is<LoginAttempt>(a => a.UserId == user.Id && !a.IsSuccess && a.FailureReason == "Password change required"),
            It.IsAny<CancellationToken>()), Times.Once);
        _attempts.VerifyNoOtherCalls();
    }

    /// <summary>The second step opened a line and this settles it: one sign-in, one line.</summary>
    [Fact]
    public async Task AfterASecondStep_ItSettlesTheLineThatStepOpened()
    {
        var challenge = Guid.NewGuid();
        _attempts.Setup(r => r.ResolveTwoFactorCeremonyAsync(
                challenge, false, "Password change required", It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.NewGuid());

        await SignInAsync(Owing(), twoFactorChallengeId: challenge);

        _attempts.Verify(r => r.ResolveTwoFactorCeremonyAsync(
            challenge, false, "Password change required", It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        _attempts.VerifyNoOtherCalls();
    }

    /// <summary>The hold comes before the session limit: no session is asked for, so none is refused.</summary>
    [Fact]
    public async Task AtTheSessionLimit_ItIsHeld_NotRefused()
    {
        _sessions.Setup(r => r.GetActiveSessionPressureAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveSessionPressure(1, Now.UtcDateTime.AddHours(1)));

        var result = await SignInAsync(Owing(), limit: new SessionSettings { MaxConcurrentSessions = 1, TerminateOldestOnMax = false });

        result.IsError.Should().BeFalse();
        result.Value.PasswordChangeTicket.Should().NotBeNull();
        NothingWasIssued();
    }

    /// <summary>
    /// An application's code comes from a session its person already has: what they have opened is not
    /// interrupted, and the next sign-in asks.
    /// </summary>
    [Fact]
    public async Task AnApplicationsSignIn_IsNotHeld()
    {
        var result = await SignInAsync(Owing(), applicationId: Guid.NewGuid());

        ShouldBeASession(result);
    }

    /// <summary>The seeded administrator's flag before their first password: there is nothing to replace.</summary>
    [Fact]
    public async Task AnAccountWithoutAPassword_IsNotHeld()
    {
        var result = await SignInAsync(TestHelpers.CreateUser(passwordHash: null, mustChangePassword: true));

        ShouldBeASession(result);
    }

    [Fact]
    public async Task AnAccountThatOwesNothing_IsNotHeld()
    {
        var result = await SignInAsync(TestHelpers.CreateUser());

        ShouldBeASession(result);
    }

    private static User Owing() => TestHelpers.CreateUser(
        passwordChangedAt: new DateTime(2026, 12, 20, 8, 3, 11, DateTimeKind.Utc).AddTicks(1234567), mustChangePassword: true);

    private static void ShouldBeASession(ErrorOr<LoginResponse> result)
    {
        result.IsError.Should().BeFalse();
        result.Value.Token!.AccessToken.Should().Be("access-token");
        result.Value.RequiresPasswordChange.Should().BeFalse();
        result.Value.PasswordChangeTicket.Should().BeNull();
    }

    private void NothingWasIssued()
    {
        _jwt.Invocations.Should().BeEmpty("no token of any kind is made");
        _sessions.Verify(r => r.CreateWithFirstTokenAsync(
            It.IsAny<UserSession>(), It.IsAny<RefreshToken>(), It.IsAny<SignInPremise>(), It.IsAny<CancellationToken>()), Times.Never);
        _idpSessions.Invocations.Should().BeEmpty();
        _lockout.Invocations.Should().BeEmpty("no sign-in is recorded and no lock is lifted");
        _devices.Invocations.Should().BeEmpty();
        _publisher.Invocations.Should().BeEmpty();
    }

    private Task<ErrorOr<LoginResponse>> SignInAsync(
        User user, bool persistent = false, Guid? applicationId = null, Guid? twoFactorChallengeId = null, SessionSettings? limit = null)
    {
        var claims = new Mock<ITokenClaimsResolver>();
        claims.Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TokenClaims([], [], []));

        return new LoginResponseBuilder(
                claims.Object, TestHelpers.CreatePlatformMfaPolicy(), _jwt.Object, _keys, _lockout.Object,
                _attempts.Object, _sessions.Object, _idpSessions.Object, _devices.Object, new Mock<IGeoIpLookup>().Object,
                new Mock<ICredentialRevocationService>().Object, _publisher.Object,
                TestHelpers.CreateOptions(new JwtSettings { Issuer = "test", AccessTokenLifetimeMinutes = 15, RefreshTokenLifetimeDays = 7 }),
                TestHelpers.CreateOptions(new IdentityProviderSettings()),
                TestHelpers.CreateOptions(new NotificationSettings { NewDeviceAlertEnabled = false }),
                TestHelpers.CreateOptions(limit ?? new SessionSettings()),
                new FixedTimeProvider(Now), TestHelpers.BrowserSignIn(), TestHelpers.ClientAddress(),
                NullLogger<LoginResponseBuilder>.Instance)
            .BuildAsync(user, "203.0.113.10", "agent", "device-1", Methods, passwordProven: true, CancellationToken.None,
                applicationId: applicationId, audience: applicationId is null ? null : "SHOP",
                twoFactorChallengeId: twoFactorChallengeId, persistent: persistent);
    }
}
