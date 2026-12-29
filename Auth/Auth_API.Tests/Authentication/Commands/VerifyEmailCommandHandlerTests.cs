using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Authentication.VerifyEmail;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Helpers;
using ErrorOr;
using Microsoft.Extensions.Logging;
using Auth.Domain.ValueObjects;

namespace Auth_API.Tests.Authentication.Commands;

public class VerifyEmailCommandHandlerTests
{
    // The setting's number, and not the one it ships with.
    private const int WrongCodesPerDay = 12;

    private readonly Mock<IUserRepository> _userRepositoryMock;
    private readonly Mock<IEmailVerificationTokenRepository> _tokenRepositoryMock;
    private readonly Mock<IOtpHasher> _otpHasherMock;
    private readonly Mock<ILoginResponseBuilder> _loginResponseBuilderMock;
    private readonly Mock<ITwoFactorChallengeService> _twoFactorChallengeServiceMock;
    private readonly Mock<IDomainEventDispatcher> _eventDispatcherMock;
    private readonly Mock<ILogger<VerifyEmailCommandHandler>> _loggerMock;
    private readonly SignInAllowanceSpy _signInAllowance = new();
    private readonly VerifyEmailCommandHandler _handler;

    public VerifyEmailCommandHandlerTests()
    {
        _userRepositoryMock = new Mock<IUserRepository>();
        _tokenRepositoryMock = new Mock<IEmailVerificationTokenRepository>();
        _otpHasherMock = new Mock<IOtpHasher>();
        _loginResponseBuilderMock = new Mock<ILoginResponseBuilder>();
        _twoFactorChallengeServiceMock = new Mock<ITwoFactorChallengeService>();
        _eventDispatcherMock = new Mock<IDomainEventDispatcher>();
        _loggerMock = new Mock<ILogger<VerifyEmailCommandHandler>>();

        _handler = HandlerWith(TestHelpers.PasskeyOnlyAdministratorRuleOff());
    }

    /// <summary>The handler over the given refusal of a passkey-only administrator, every other part as <c>_handler</c>.</summary>
    private VerifyEmailCommandHandler HandlerWith(
        PasskeyOnlyAdministratorRule passkeyOnlyAdministrator, int wrongCodesPerDay = WrongCodesPerDay) => new(
        _userRepositoryMock.Object,
        _tokenRepositoryMock.Object,
        _otpHasherMock.Object,
        _loginResponseBuilderMock.Object,
        _twoFactorChallengeServiceMock.Object,
        _eventDispatcherMock.Object,
        TestHelpers.CreateAccountLockout(_userRepositoryMock.Object),
        passkeyOnlyAdministrator,
        _signInAllowance,
        TestHelpers.CreateOptions(new EmailSettings { MaxWrongCodesPerDay = wrongCodesPerDay }),
        _loggerMock.Object);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_ValidOtpByEmail_PasskeyOnlyAdministrator_ConfirmsButRefusesTheSignIn(bool secondFactorOn)
    {
        // S20 PR B, D-S20-4 (ii-s): the address stays verified; only the courtesy sign-in is
        // refused, before any challenge or token.
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId, emailConfirmed: false, twoFactorEnabled: secondFactorOn);
        var token = TestHelpers.CreateEmailVerificationToken(userId: userId);
        var command = new VerifyEmailCommand(null, "123456", user.Email, "127.0.0.1", "TestAgent/1.0");
        _userRepositoryMock.Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _tokenRepositoryMock.Setup(r => r.GetValidTokenForUserAsync(userId, It.IsAny<CancellationToken>())).ReturnsAsync(token);
        SetupCodeWins(token);
        _otpHasherMock.Setup(h => h.Verify(It.IsAny<string>(), "123456", token.OtpHash)).Returns(true);
        SetupTokenBuilder();

        var result = await HandlerWith(TestHelpers.PasskeyOnlyAdministratorRuleOn(
                new QualifyingSecondFactors(Totp: false, Passkey: true), holdsPlatformAuthority: true))
            .Handle(command, CancellationToken.None);

        result.FirstError.Code.Should().Be(AuthErrors.PasskeyRequired.Code);
        _userRepositoryMock.Verify(r => r.ConfirmEmailAsync(userId, userId, It.IsAny<CancellationToken>()), Times.Once());
        _twoFactorChallengeServiceMock.Verify(s => s.CreateChallengeAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()), Times.Never);
        _loginResponseBuilderMock.Verify(b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()), Times.Never);
        _eventDispatcherMock.Verify(d => d.DispatchEventsAsync(It.IsAny<Auth.Domain.Primitives.AggregateRoot>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_ValidOtpByEmail_AutomaticallyLockedAccount_SignsInAndLeavesTheLock()
    {
        // Arrange — strangers locked the account while its address was still
        // unconfirmed. The code proves the mailbox, so the courtesy sign-in is
        // admitted as it always was; it proves nothing about the password, so it
        // no longer lifts the lock (owner decision G8): passwordProven is false,
        // and the statement that records the success leaves the lock columns.
        var lockedUser = CreateLockedUnconfirmedUser(failedLoginAttempts: 5, lockoutEnd: DateTime.UtcNow.AddMinutes(15));
        var token = TestHelpers.CreateEmailVerificationToken(userId: lockedUser.Id);
        var command = new VerifyEmailCommand(null, "123456", lockedUser.Email, "127.0.0.1", "TestAgent/1.0");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(lockedUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lockedUser);
        _tokenRepositoryMock
            .Setup(r => r.GetValidTokenForUserAsync(lockedUser.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(token);
        SetupCodeWins(token);
        _otpHasherMock
            .Setup(h => h.Verify(It.IsAny<string>(), "123456", token.OtpHash))
            .Returns(true);
        SetupTokenBuilder();

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.Login!.Token.Should().NotBeNull();
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(lockedUser, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), AuthenticationMethods.EmailCode, false, It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Once());
        _userRepositoryMock.Verify(
            r => r.ClearAutomaticLockAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never());
        _userRepositoryMock.Verify(
            r => r.RepairLapsedLockAsync(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task Handle_ValidOtpByEmail_AdministrativelyLockedAccount_ConfirmsButRefusesTheSignIn()
    {
        // Arrange — an administrator's lock (no expiry, counter untouched): the
        // address is verified and stays verified, but no session is handed out
        var lockedUser = CreateLockedUnconfirmedUser(failedLoginAttempts: 0, lockoutEnd: null);
        var token = TestHelpers.CreateEmailVerificationToken(userId: lockedUser.Id);
        var command = new VerifyEmailCommand(null, "123456", lockedUser.Email, "127.0.0.1", "TestAgent/1.0");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(lockedUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lockedUser);
        _tokenRepositoryMock
            .Setup(r => r.GetValidTokenForUserAsync(lockedUser.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(token);
        SetupCodeWins(token);
        _otpHasherMock
            .Setup(h => h.Verify(It.IsAny<string>(), "123456", token.OtpHash))
            .Returns(true);
        SetupTokenBuilder();

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.AccountLocked");
        _userRepositoryMock.Verify(
            r => r.ConfirmEmailAsync(lockedUser.Id, lockedUser.Id, It.IsAny<CancellationToken>()),
            Times.Once());
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never());
    }

    [Fact]
    public async Task Handle_ValidOtpByEmail_LapsedLock_AdministratorLockedBeforeTheRepair_IsJudgedAsItIsNow()
    {
        // Review 64 F10: the lock lapsed, but an administrator locked the account
        // before the repair (which then matched nothing). The re-read shows the
        // administrator's lock, which the courtesy sign-in honours.
        var lapsed = CreateLockedUnconfirmedUser(failedLoginAttempts: 5, lockoutEnd: DateTime.UtcNow.AddMinutes(-1));
        ArrangeValidCode(lapsed);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(lapsed.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateLockedUnconfirmedUser(failedLoginAttempts: 0, lockoutEnd: null, id: lapsed.Id));

        var result = await _handler.Handle(
            new VerifyEmailCommand(null, "123456", lapsed.Email, "127.0.0.1", "TestAgent/1.0"), CancellationToken.None);

        result.FirstError.Code.Should().Be("User.AccountLocked");
        _userRepositoryMock.Verify(r => r.ConfirmEmailAsync(lapsed.Id, lapsed.Id, It.IsAny<CancellationToken>()), Times.Once());
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never());
    }

    [Fact]
    public async Task Handle_ValidOtpByEmail_LapsedLock_AccountGoneBeforeTheReread_IsRefusedNotThrown()
    {
        var lapsed = CreateLockedUnconfirmedUser(failedLoginAttempts: 5, lockoutEnd: DateTime.UtcNow.AddMinutes(-1));
        ArrangeValidCode(lapsed);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(lapsed.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var result = await _handler.Handle(
            new VerifyEmailCommand(null, "123456", lapsed.Email, "127.0.0.1", "TestAgent/1.0"), CancellationToken.None);

        result.FirstError.Code.Should().Be(EmailVerificationErrors.UserNotFound.Code);
    }

    /// <summary>OI-318. Deliberate break, verified red: the line written whatever the answer.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheLogSaysCompleted_OnlyWhenThereIsASession(bool heldForANewPassword)
    {
        var user = TestHelpers.CreateUser(emailConfirmed: false);
        ArrangeValidCode(user);
        if (heldForANewPassword)
        {
            SetupTokenBuilder(new LoginResponse { RequiresPasswordChange = true, PasswordChangeTicket = "a-ticket" });
        }

        var result = await _handler.Handle(
            new VerifyEmailCommand(null, "123456", user.Email, "127.0.0.1", "TestAgent/1.0"), CancellationToken.None);

        result.Value.Login!.RequiresPasswordChange.Should().Be(heldForANewPassword);
        _loggerMock.Invocations.Any(call => call.Arguments.Any(argument =>
                argument?.ToString()?.Contains("Auto sign-in completed", StringComparison.Ordinal) == true))
            .Should().Be(!heldForANewPassword);
    }

    private void ArrangeValidCode(User user)
    {
        var token = TestHelpers.CreateEmailVerificationToken(userId: user.Id);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _tokenRepositoryMock
            .Setup(r => r.GetValidTokenForUserAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(token);
        SetupCodeWins(token);
        _otpHasherMock
            .Setup(h => h.Verify(It.IsAny<string>(), "123456", token.OtpHash))
            .Returns(true);
        SetupTokenBuilder();
    }

    private static User CreateLockedUnconfirmedUser(int failedLoginAttempts, DateTime? lockoutEnd, Guid? id = null) => new(
        id: id ?? Guid.NewGuid(),
        email: "locked@example.com",
        normalizedEmail: "LOCKED@EXAMPLE.COM",
        passwordHash: "TestPasswordHash",
        firstName: "Test",
        lastName: "User",
        displayName: null,
        phoneNumber: null,
        status: UserStatus.Locked,
        emailConfirmed: false,
        phoneConfirmed: false,
        twoFactorEnabled: false,
        failedLoginAttempts: failedLoginAttempts,
        lockoutEnd: lockoutEnd,
        lastLoginAt: null,
        passwordChangedAt: DateTime.UtcNow,
        mustChangePassword: false,
        preferredLanguage: "en",
        timeZone: "UTC",
        metadata: null,
        isSystemUser: false,
        createdAt: DateTime.UtcNow,
        createdBy: Guid.NewGuid(),
        modifiedAt: null,
        modifiedBy: null);

    private static LoginResponse CreateLoginResponse() => new()
    {
        Token = new TokenResponse
        {
            AccessToken = "access-token",
            RefreshToken = "refresh-token",
            ExpiresIn = 900,
            RefreshExpiresIn = 604800
        },
        User = new UserInfo
        {
            Id = Guid.NewGuid(),
            Email = "test@example.com",
            FirstName = "Test",
            LastName = "User"
        }
    };

    private void SetupTokenBuilder(LoginResponse? answer = null)
    {
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(
                It.IsAny<User>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(answer ?? CreateLoginResponse());
    }

    // The reservation and the consumption each answer whether THIS request won.
    private void SetupCodeWins(EmailVerificationToken token)
    {
        _tokenRepositoryMock
            .Setup(r => r.TryReserveAttemptAsync(token, WrongCodesPerDay, It.IsAny<CancellationToken>()))
            .ReturnsAsync(token.AttemptCount + 1);
        _tokenRepositoryMock
            .Setup(r => r.TryConsumeAsync(token.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
    }

    [Fact]
    public async Task Handle_ValidOtpByUserId_ConfirmsEmailWithoutIssuingTokens()
    {
        // Arrange: the admin (user-id-keyed) path must confirm only — an admin
        // verifying another user must never receive that user's tokens.
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId, emailConfirmed: false);
        var token = TestHelpers.CreateEmailVerificationToken(userId: userId);
        var command = new VerifyEmailCommand(userId, "123456");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _tokenRepositoryMock
            .Setup(r => r.GetValidTokenForUserAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(token);
        SetupCodeWins(token);
        _otpHasherMock
            .Setup(h => h.Verify(It.IsAny<string>(), "123456", token.OtpHash))
            .Returns(true);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.Login.Should().BeNull();
        _tokenRepositoryMock.Verify(
            r => r.TryReserveAttemptAsync(token, WrongCodesPerDay, It.IsAny<CancellationToken>()),
            Times.Once());
        _tokenRepositoryMock.Verify(
            r => r.TryConsumeAsync(token.Id, It.IsAny<CancellationToken>()),
            Times.Once());
        _userRepositoryMock.Verify(
            r => r.ConfirmEmailAsync(userId, userId, It.IsAny<CancellationToken>()),
            Times.Once());
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never());
    }

    [Fact]
    public async Task Handle_ValidOtpByEmail_ConfirmsEmailAndSignsUserIn()
    {
        // Arrange: the anonymous (email-keyed) self-service path confirms the
        // address and issues a session in one step.
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId, emailConfirmed: false);
        var token = TestHelpers.CreateEmailVerificationToken(userId: userId);
        var command = new VerifyEmailCommand(null, "123456", user.Email, "127.0.0.1", "TestAgent/1.0");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _tokenRepositoryMock
            .Setup(r => r.GetValidTokenForUserAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(token);
        SetupCodeWins(token);
        _otpHasherMock
            .Setup(h => h.Verify(It.IsAny<string>(), "123456", token.OtpHash))
            .Returns(true);
        SetupTokenBuilder();

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.Login.Should().NotBeNull();
        result.Value.Login!.Token.Should().NotBeNull();
        _userRepositoryMock.Verify(
            r => r.ConfirmEmailAsync(userId, userId, It.IsAny<CancellationToken>()),
            Times.Once());
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(user, "127.0.0.1", It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Once());
        _eventDispatcherMock.Verify(
            d => d.DispatchEventsAsync(user, It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_ValidOtpByEmail_WithTwoFactorEnabled_ReturnsChallengeInsteadOfTokens()
    {
        // Arrange: defensive parity with login — if the account has two-factor
        // enabled we hand back a pending-2FA response, never tokens.
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId, emailConfirmed: false, twoFactorEnabled: true);
        var token = TestHelpers.CreateEmailVerificationToken(userId: userId);
        var command = new VerifyEmailCommand(null, "123456", user.Email, "127.0.0.1", "TestAgent/1.0");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _tokenRepositoryMock
            .Setup(r => r.GetValidTokenForUserAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(token);
        SetupCodeWins(token);
        _otpHasherMock
            .Setup(h => h.Verify(It.IsAny<string>(), "123456", token.OtpHash))
            .Returns(true);
        _twoFactorChallengeServiceMock
            .Setup(s => s.CreateChallengeAsync(
                user, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IssuedTwoFactorChallenge("challenge-token", ["recovery"], new EmailCodeSent(new DateTime(2026, 10, 26, 12, 10, 0, DateTimeKind.Utc), "p****n@example.com", 2)));

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.Login.Should().NotBeNull();
        result.Value.Login!.RequiresTwoFactor.Should().BeTrue();
        result.Value.Login!.TwoFactorChallengeToken.Should().Be("challenge-token");
        // The gate hands on whatever the service issued (review of #108, F4).
        result.Value.Login!.TwoFactorMethods.Should().Equal("recovery");
        result.Value.Login!.TwoFactorEmailCode!.MaskedEmail.Should().Be("p****n@example.com");
        result.Value.Login!.Token.Should().BeNull();
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never());
    }

    [Fact]
    public async Task Handle_InvalidOtpFormat_ReturnsError()
    {
        // Arrange
        var command = new VerifyEmailCommand(Guid.NewGuid(), "abc");

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(EmailVerificationErrors.InvalidOtpFormat.Code);
    }

    [Fact]
    public async Task Handle_UserNotFound_ReturnsError()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = new VerifyEmailCommand(userId, "123456");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(EmailVerificationErrors.UserNotFound.Code);
    }

    [Fact]
    public async Task Handle_EmailAlreadyVerified_ReturnsError()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId, emailConfirmed: true);
        var command = new VerifyEmailCommand(userId, "123456");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(EmailVerificationErrors.EmailAlreadyVerified.Code);
    }

    [Fact]
    public async Task Handle_NoValidToken_ReturnsError()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId, emailConfirmed: false);
        var command = new VerifyEmailCommand(userId, "123456");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _tokenRepositoryMock
            .Setup(r => r.GetValidTokenForUserAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((EmailVerificationToken?)null);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(EmailVerificationErrors.InvalidOrExpiredOtp.Code);
    }

    #region OI-346: the wrong codes of an account's day

    private static VerifyEmailCommand WithTheRightCode(User user, bool byEmail) =>
        byEmail
            ? new VerifyEmailCommand(null, "123456", user.Email, "127.0.0.1", "agent")
            : new VerifyEmailCommand(user.Id, "123456");

    [Theory]
    [InlineData(true, WrongCodesPerDay, WrongCodesPerDay)]
    [InlineData(false, WrongCodesPerDay, WrongCodesPerDay)]
    // A number below the five tries of one code counts as five.
    [InlineData(true, 1, 5)]
    public async Task Handle_ADayThatIsFull_RefusesARightCode_AndComparesNothing(bool byEmail, int perDay, int enforced)
    {
        var (user, token) = ArrangeByEmail(codeIsRight: true);
        _tokenRepositoryMock
            .Setup(r => r.TryReserveAttemptAsync(token, enforced, It.IsAny<CancellationToken>()))
            .ReturnsAsync(EmailVerificationErrors.WrongCodeLimitReached);

        var result = await HandlerWith(TestHelpers.PasskeyOnlyAdministratorRuleOff(), perDay)
            .Handle(WithTheRightCode(user, byEmail), CancellationToken.None);

        result.FirstError.Should().Be(EmailVerificationErrors.WrongCodeLimitReached);
        _otpHasherMock.Verify(h => h.Verify(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _tokenRepositoryMock.Verify(r => r.TryConsumeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _userRepositoryMock.Verify(
            r => r.ConfirmEmailAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _loginResponseBuilderMock.VerifyNoOtherCalls();
        _signInAllowance.SecretsAccepted.Should().Be(0);
        VerifyRefusalLogged(user, EmailVerificationErrors.WrongCodeLimitReached.Code);
    }

    [Theory]
    [InlineData(true, false, "EmailVerification.TooManyAttempts")]
    [InlineData(false, false, "EmailVerification.TooManyAttempts")]
    [InlineData(true, true, "EmailVerification.WrongCodeLimitReached")]
    [InlineData(false, true, "EmailVerification.WrongCodeLimitReached")]
    public async Task Handle_ACodeWithItsFiveSpent_NamesTheDayFirst(bool byEmail, bool dayIsFull, string expected)
    {
        // "Ask for a new code" helps while the day is open, and only then.
        var (user, token) = ArrangeByEmail(codeIsRight: true, attemptCount: EmailVerificationToken.MaxAttempts);
        _tokenRepositoryMock
            .Setup(r => r.TryReserveAttemptAsync(token, WrongCodesPerDay, It.IsAny<CancellationToken>()))
            .ReturnsAsync(dayIsFull ? EmailVerificationErrors.WrongCodeLimitReached : EmailVerificationErrors.InvalidOrExpiredOtp);

        var result = await _handler.Handle(WithTheRightCode(user, byEmail), CancellationToken.None);

        result.FirstError.Code.Should().Be(expected);
        _otpHasherMock.Verify(h => h.Verify(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        VerifyRefusalLogged(user, expected);
    }

    private void VerifyRefusalLogged(User user, string reason) =>
        _loggerMock.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains(user.Id.ToString()) && v.ToString()!.Contains(reason)),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);

    #endregion

    [Fact]
    public async Task Handle_InvalidOtp_IncrementsAttemptCount()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId, emailConfirmed: false);
        var token = TestHelpers.CreateEmailVerificationToken(userId: userId, attemptCount: 0);
        var command = new VerifyEmailCommand(userId, "999999");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _tokenRepositoryMock
            .Setup(r => r.GetValidTokenForUserAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(token);
        SetupCodeWins(token);
        _otpHasherMock
            .Setup(h => h.Verify(It.IsAny<string>(), "999999", token.OtpHash))
            .Returns(false);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert: the attempt was counted before the code was checked, and it
        // stays counted — nothing is consumed and nothing confirmed.
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(EmailVerificationErrors.InvalidOrExpiredOtp.Code);
        _tokenRepositoryMock.Verify(
            r => r.TryReserveAttemptAsync(token, WrongCodesPerDay, It.IsAny<CancellationToken>()),
            Times.Once());
        _tokenRepositoryMock.Verify(
            r => r.TryConsumeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never());
        _userRepositoryMock.Verify(
            r => r.ConfirmEmailAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifyEmail_LostConsume_NoSignIn(bool reservationRefused)
    {
        // Two correct codes arriving together both pass the read and the check;
        // only one consumes the token. And a reservation can be refused after the
        // read passed: spent by a concurrent request, or superseded by a resend.
        // The loser confirms nothing and signs no one in.
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId, emailConfirmed: false);
        var token = TestHelpers.CreateEmailVerificationToken(userId: userId);
        var command = new VerifyEmailCommand(null, "123456", user.Email, "127.0.0.1", "TestAgent/1.0");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _tokenRepositoryMock
            .Setup(r => r.GetValidTokenForUserAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(token);
        _tokenRepositoryMock
            .Setup(r => r.TryReserveAttemptAsync(token, WrongCodesPerDay, It.IsAny<CancellationToken>()))
            .ReturnsAsync(reservationRefused ? EmailVerificationErrors.InvalidOrExpiredOtp : (ErrorOr<int>)1);
        _tokenRepositoryMock
            .Setup(r => r.TryConsumeAsync(token.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _otpHasherMock
            .Setup(h => h.Verify(It.IsAny<string>(), "123456", token.OtpHash))
            .Returns(true);
        SetupTokenBuilder();

        var result = await _handler.Handle(command, CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(EmailVerificationErrors.InvalidOrExpiredOtp.Code);
        _userRepositoryMock.Verify(
            r => r.ConfirmEmailAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never());
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never());
        _otpHasherMock.Verify(
            h => h.Verify(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
            reservationRefused ? Times.Never() : Times.Once());
    }

    [Fact]
    public async Task Handle_UnknownEmail_ReturnsInvalidOtpNotUserNotFound()
    {
        // Arrange: unknown email must not reveal account existence.
        var command = new VerifyEmailCommand(null, "123456", "unknown@example.com");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("unknown@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(EmailVerificationErrors.InvalidOrExpiredOtp.Code);
    }

    [Fact]
    public async Task VerifyEmailForAConfirmedAccount_AnswersExactlyAsAnUnknownAddress()
    {
        // The anonymous, email-keyed path is reachable twenty times a minute
        // per client. Until this test a confirmed account answered "already
        // verified" here while an unknown address answered "invalid code" — a
        // registered-or-not oracle that needed no code at all. The admin path,
        // keyed by user id, keeps the real answer (the test above this block).
        var confirmed = TestHelpers.CreateUser(email: "verified@example.com", emailConfirmed: true);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("verified@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(confirmed);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("unknown@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var forConfirmed = await _handler.Handle(new VerifyEmailCommand(null, "123456", "verified@example.com"), CancellationToken.None);
        var forUnknown = await _handler.Handle(new VerifyEmailCommand(null, "123456", "unknown@example.com"), CancellationToken.None);

        forConfirmed.IsError.Should().BeTrue();
        forConfirmed.FirstError.Code.Should().Be(forUnknown.FirstError.Code);
        forConfirmed.FirstError.Code.Should().Be(EmailVerificationErrors.InvalidOrExpiredOtp.Code);
        _tokenRepositoryMock.Verify(
            r => r.GetValidTokenForUserAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "a confirmed account has no code to check and must not look as if it did");
    }

    #region OI-326 B1: the sign-in allowance

    private (User User, EmailVerificationToken Token) ArrangeByEmail(bool codeIsRight, int attemptCount = 0)
    {
        var user = TestHelpers.CreateUser(emailConfirmed: false);
        var token = TestHelpers.CreateEmailVerificationToken(userId: user.Id, attemptCount: attemptCount);
        _userRepositoryMock.Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _userRepositoryMock.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _tokenRepositoryMock.Setup(r => r.GetValidTokenForUserAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(token);
        SetupCodeWins(token);
        _otpHasherMock.Setup(h => h.Verify(It.IsAny<string>(), "123456", token.OtpHash)).Returns(codeIsRight);
        SetupTokenBuilder();
        return (user, token);
    }

    [Fact]
    public async Task Handle_ValidOtpByEmail_MarksTheSuccess_AfterAskingTheAccountsWindow()
    {
        var (user, _) = ArrangeByEmail(codeIsRight: true);

        var result = await _handler.Handle(new VerifyEmailCommand(null, "123456", user.Email, "127.0.0.1", "agent"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _signInAllowance.SecretsAccepted.Should().Be(1);
        _signInAllowance.Proofs.Should().Equal(SignInProof.Account(user.Id));
    }

    [Fact]
    public async Task Handle_WrongOtpByEmail_MarksNothing()
    {
        var (user, _) = ArrangeByEmail(codeIsRight: false);

        var result = await _handler.Handle(new VerifyEmailCommand(null, "123456", user.Email, "127.0.0.1", "agent"), CancellationToken.None);

        result.IsError.Should().BeTrue();
        _signInAllowance.SecretsAccepted.Should().Be(0);
    }

    [Fact]
    public async Task Handle_ValidOtpByUserId_MarksTheSuccess_NamingTheAccount()
    {
        var (user, _) = ArrangeByEmail(codeIsRight: true);

        var result = await _handler.Handle(new VerifyEmailCommand(user.Id, "123456"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _signInAllowance.SecretsAccepted.Should().Be(1);
        _signInAllowance.Proofs.Should().Equal(SignInProof.Account(user.Id));
    }

    #endregion

    [Fact]
    public async Task Handle_ValidOtpByEmail_ThenAPasskeyOnlyRefusal_StillMarksTheSuccess()
    {
        var (user, _) = ArrangeByEmail(codeIsRight: true);

        var result = await HandlerWith(TestHelpers.PasskeyOnlyAdministratorRuleOn(
                new QualifyingSecondFactors(Totp: false, Passkey: true), holdsPlatformAuthority: true))
            .Handle(new VerifyEmailCommand(null, "123456", user.Email, "127.0.0.1", "agent"), CancellationToken.None);

        result.FirstError.Code.Should().Be(AuthErrors.PasskeyRequired.Code);
        _signInAllowance.SecretsAccepted.Should().Be(1, "a refusal after a right code is no failure");
    }
}
