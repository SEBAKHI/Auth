using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Authentication.Login;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Primitives;
using Auth_API.Tests.Helpers;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Auth.Domain.ValueObjects;

namespace Auth_API.Tests.Authentication.Commands;

/// <summary>
/// Unit tests for LoginCommandHandler.
/// </summary>
public class LoginCommandHandlerTests
{
    private readonly Mock<IUserRepository> _userRepositoryMock;
    private readonly Mock<ILoginAttemptRepository> _loginAttemptRepositoryMock;
    private readonly Mock<IAccountDeletionRequestRepository> _accountDeletionRequestRepositoryMock;
    private readonly Mock<IPasswordHasher> _passwordHasherMock;
    private readonly Mock<ILoginResponseBuilder> _loginResponseBuilderMock;
    private readonly Mock<ITwoFactorChallengeService> _twoFactorChallengeServiceMock;
    private readonly Mock<IDomainEventDispatcher> _eventDispatcherMock;
    private readonly Mock<ILogger<LoginCommandHandler>> _loggerMock;
    private readonly PasswordSettings _passwordSettings;
    private readonly LoginCommandHandler _handler;
    private readonly SignInAllowanceSpy _signInAllowance = new();

    public LoginCommandHandlerTests()
    {
        _userRepositoryMock = new Mock<IUserRepository>();
        _loginAttemptRepositoryMock = new Mock<ILoginAttemptRepository>();
        _accountDeletionRequestRepositoryMock = new Mock<IAccountDeletionRequestRepository>();
        _passwordHasherMock = new Mock<IPasswordHasher>();
        _loginResponseBuilderMock = new Mock<ILoginResponseBuilder>();
        _twoFactorChallengeServiceMock = new Mock<ITwoFactorChallengeService>();
        _eventDispatcherMock = new Mock<IDomainEventDispatcher>();
        _loggerMock = new Mock<ILogger<LoginCommandHandler>>();

        _passwordSettings = TestHelpers.CreatePasswordSettings();

        // After a correct password the handler reads the lock columns again
        // (X12, review 64 F1). Here the row is active by then unless a test says
        // otherwise; AccountLockLoginTests drive that read on purpose.
        _userRepositoryMock
            .Setup(r => r.GetLockStateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccountLockState(UserStatus.Active, 0, null));

        _handler = HandlerWith(TestHelpers.PasskeyOnlyAdministratorRuleOff());
    }

    /// <summary>The handler over the given refusal of a passkey-only administrator, every other part as <c>_handler</c>.</summary>
    private LoginCommandHandler HandlerWith(PasskeyOnlyAdministratorRule passkeyOnlyAdministrator) => new(
        _userRepositoryMock.Object,
        _loginAttemptRepositoryMock.Object,
        _accountDeletionRequestRepositoryMock.Object,
        _passwordHasherMock.Object,
        _loginResponseBuilderMock.Object,
        _twoFactorChallengeServiceMock.Object,
        _eventDispatcherMock.Object,
        TestHelpers.CreatePasswordDoor(
            _userRepositoryMock.Object, _loginAttemptRepositoryMock.Object, _passwordHasherMock.Object, _passwordSettings,
            signInAllowance: _signInAllowance),
        passkeyOnlyAdministrator,
        _signInAllowance,
        TestHelpers.CreateOptions(_passwordSettings),
        _loggerMock.Object);

    private static LoginCommand CreateCommand(
        string email = "test@example.com",
        string password = "ValidPass1!",
        string? ipAddress = "127.0.0.1",
        string? userAgent = "TestAgent/1.0",
        string? deviceId = null)
        => new(email, password, ipAddress, userAgent, deviceId);

    private LoginResponse CreateLoginResponse() => new()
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

    [Fact]
    public async Task Handle_ValidCredentials_ReturnsLoginResponse()
    {
        // Arrange
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email);
        var loginResponse = CreateLoginResponse();

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(true);

        _passwordHasherMock
            .Setup(h => h.NeedsRehash(user.PasswordHash!))
            .Returns(false);

        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.Should().Be(loginResponse);
    }

    [Fact]
    public async Task Handle_UserNotFound_ReturnsInvalidCredentialsAndRecordsAttempt()
    {
        // Arrange
        var command = CreateCommand(email: "unknown@example.com");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(command.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.InvalidCredentials");

        VerifyFailureRecorded("User not found", Times.Once());
    }

    [Fact]
    public async Task Handle_InactiveAccount_ReturnsAccountInactiveError()
    {
        // Arrange
        var user = TestHelpers.CreateUser(status: UserStatus.Inactive);
        var command = CreateCommand(email: user.Email);

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.AccountInactive");
    }

    [Fact]
    public async Task Handle_PendingAccount_ReturnsAccountPendingError()
    {
        // Arrange
        var user = TestHelpers.CreateUser(status: UserStatus.Pending);
        var command = CreateCommand(email: user.Email);

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.AccountPending");
    }

    [Fact]
    public async Task Handle_LockedAccount_ReturnsAccountLockedError()
    {
        // Arrange
        var user = new User(
            id: Guid.NewGuid(),
            email: "locked@example.com",
            normalizedEmail: "LOCKED@EXAMPLE.COM",
            passwordHash: "TestPasswordHash",
            firstName: "Test",
            lastName: "User",
            displayName: null,
            phoneNumber: null,
            status: UserStatus.Locked,
            emailConfirmed: true,
            phoneConfirmed: false,
            twoFactorEnabled: false,
            failedLoginAttempts: 5,
            lockoutEnd: DateTime.UtcNow.AddMinutes(15),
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

        var command = CreateCommand(email: user.Email);

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        // User has a lockoutEnd timestamp, so the time-bounded error code is expected.
        result.FirstError.Code.Should().Be("User.AccountLockedUntil");
    }

    [Fact]
    public async Task Handle_ExpiredLockout_RepairsTheLockKeepingTheCountAndContinues()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var email = "locked-expired@example.com";

        // User with Locked status but expired lockout (lockoutEnd in the past)
        var lockedUser = new User(
            id: userId,
            email: email,
            normalizedEmail: email.ToUpperInvariant(),
            passwordHash: "TestPasswordHash",
            firstName: "Test",
            lastName: "User",
            displayName: null,
            phoneNumber: null,
            status: UserStatus.Locked,
            emailConfirmed: true,
            phoneConfirmed: false,
            twoFactorEnabled: false,
            failedLoginAttempts: 5,
            lockoutEnd: DateTime.UtcNow.AddMinutes(-1), // expired lockout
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

        var unlockedUser = TestHelpers.CreateUser(id: userId, email: email);
        var command = CreateCommand(email: email);
        var loginResponse = CreateLoginResponse();

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lockedUser);

        // The repair reads the row back; the sign-in goes on with that read.
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(unlockedUser);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, unlockedUser.PasswordHash!))
            .Returns(true);

        _passwordHasherMock
            .Setup(h => h.NeedsRehash(unlockedUser.PasswordHash!))
            .Returns(false);

        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(unlockedUser, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();

        // Repaired by the lapse statement, which keeps the count under Enforce:
        // waiting out a lock no longer wipes it (X12).
        _userRepositoryMock.Verify(
            r => r.RepairLapsedLockAsync(userId, false, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_LockedAccount_FamiliarSource_SignsInAndOnlyTheSuccessLiftsTheLock()
    {
        // Arrange — locked by strangers' wrong passwords (timed, counter at the
        // threshold), but this device has signed in before: the lock is for them
        var lockedUser = new User(
            id: Guid.NewGuid(),
            email: "owner@example.com",
            normalizedEmail: "OWNER@EXAMPLE.COM",
            passwordHash: "TestPasswordHash",
            firstName: "Test",
            lastName: "User",
            displayName: null,
            phoneNumber: null,
            status: UserStatus.Locked,
            emailConfirmed: true,
            phoneConfirmed: false,
            twoFactorEnabled: false,
            failedLoginAttempts: 5,
            lockoutEnd: DateTime.UtcNow.AddMinutes(15),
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

        var command = CreateCommand(email: lockedUser.Email, deviceId: "known-device");
        var loginResponse = CreateLoginResponse();

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(lockedUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lockedUser);
        _loginAttemptRepositoryMock
            .Setup(r => r.HasSucceededFromAsync(
                lockedUser.Id, command.IpAddress, command.DeviceId, It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, lockedUser.PasswordHash!))
            .Returns(true);
        _passwordHasherMock
            .Setup(h => h.NeedsRehash(lockedUser.PasswordHash!))
            .Returns(false);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(lockedUser, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert — the owner gets in, and it is the completed sign-in, proving the
        // password, that lifts the lock (passwordProven: true reaches the one
        // statement that records it). Nothing lifts it before that.
        result.IsError.Should().BeFalse();
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(lockedUser, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), AuthenticationMethods.Password, true, It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Once);
        _userRepositoryMock.Verify(
            r => r.ClearAutomaticLockAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _userRepositoryMock.Verify(
            r => r.RepairLapsedLockAsync(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_AdministrativeLock_FamiliarSource_IsStillRefused()
    {
        // Arrange — locked by an administrator: no expiry, counter untouched.
        // Familiarity must not open that door; it is an incident-response decision.
        var adminLocked = new User(
            id: Guid.NewGuid(),
            email: "incident@example.com",
            normalizedEmail: "INCIDENT@EXAMPLE.COM",
            passwordHash: "TestPasswordHash",
            firstName: "Test",
            lastName: "User",
            displayName: null,
            phoneNumber: null,
            status: UserStatus.Locked,
            emailConfirmed: true,
            phoneConfirmed: false,
            twoFactorEnabled: false,
            failedLoginAttempts: 0,
            lockoutEnd: null,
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

        var command = CreateCommand(email: adminLocked.Email, deviceId: "known-device");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(adminLocked.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(adminLocked);
        _loginAttemptRepositoryMock
            .Setup(r => r.HasSucceededFromAsync(
                It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.AccountLocked");
        _passwordHasherMock.Verify(
            h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_LockedAccount_UnfamiliarSource_IsRefusedAndRecorded()
    {
        // Arrange — the stranger's own request against the lock they raised
        var lockedUser = new User(
            id: Guid.NewGuid(),
            email: "target@example.com",
            normalizedEmail: "TARGET@EXAMPLE.COM",
            passwordHash: "TestPasswordHash",
            firstName: "Test",
            lastName: "User",
            displayName: null,
            phoneNumber: null,
            status: UserStatus.Locked,
            emailConfirmed: true,
            phoneConfirmed: false,
            twoFactorEnabled: false,
            failedLoginAttempts: 5,
            lockoutEnd: DateTime.UtcNow.AddMinutes(15),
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

        var command = CreateCommand(email: lockedUser.Email);

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(lockedUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lockedUser);
        _loginAttemptRepositoryMock
            .Setup(r => r.HasSucceededFromAsync(
                lockedUser.Id, command.IpAddress, command.DeviceId, It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.AccountLockedUntil");
        _loginAttemptRepositoryMock.Verify(
            r => r.CreateAsync(
                It.Is<LoginAttempt>(a => a.FailureReason == Auth.Domain.Constants.LoginFailureReasons.AccountLocked),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _passwordHasherMock.Verify(
            h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_NoClientAddress_SkipsThePerSourceCeiling()
    {
        // Arrange — nothing to attribute the attempt to, so nothing extra to refuse
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email, ipAddress: null);

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(true);
        _passwordHasherMock
            .Setup(h => h.NeedsRehash(user.PasswordHash!))
            .Returns(false);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        _loginAttemptRepositoryMock.Verify(
            r => r.HasReachedSourceFailureCeilingAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_TooManyFailuresFromThisSource_RefusesBeforeVerifyingThePassword()
    {
        // Arrange — an active account, but this address has already spent its allowance
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email);

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _loginAttemptRepositoryMock
            .Setup(r => r.HasReachedSourceFailureCeilingAsync(user.Id, command.IpAddress!, It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert — refused as locked (the generic, undated answer: the address is
        // refused, not the account) and no Argon2 work was spent on it
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.AccountLocked");
        _passwordHasherMock.Verify(
            h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
        _userRepositoryMock.Verify(
            r => r.RecordFailedLoginAsync(It.IsAny<Guid>(), It.IsAny<int?>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_LockedAccount_FamiliarSource_WrongPassword_KeepsTheLock()
    {
        // Arrange — familiarity opens the door to password verification, not past it
        var lockedUser = CreateAutomaticallyLockedUser("owner-typo@example.com");
        var command = CreateCommand(email: lockedUser.Email, deviceId: "known-device");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(lockedUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lockedUser);
        _loginAttemptRepositoryMock
            .Setup(r => r.HasSucceededFromAsync(
                lockedUser.Id, command.IpAddress, command.DeviceId, It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, lockedUser.PasswordHash!))
            .Returns(false);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.InvalidCredentials");
        _userRepositoryMock.Verify(
            r => r.RecordFailedLoginAsync(lockedUser.Id, It.IsAny<int?>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _userRepositoryMock.Verify(
            r => r.ClearAutomaticLockAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_LockedAccount_FamiliarSource_WithTwoFactor_IssuesTheChallengeAndKeepsTheLock()
    {
        // Arrange — the second step completes the sign-in under the automatic lock
        // (it refuses only an administrator's), so nothing is lifted before the
        // challenge: a sign-in that stops at the second factor leaves the lock.
        var lockedUser = CreateAutomaticallyLockedUser("owner-2fa@example.com", twoFactorEnabled: true);
        var command = CreateCommand(email: lockedUser.Email, deviceId: "known-device");
        var order = new List<string>();

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(lockedUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lockedUser);
        _loginAttemptRepositoryMock
            .Setup(r => r.HasSucceededFromAsync(
                lockedUser.Id, command.IpAddress, command.DeviceId, It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, lockedUser.PasswordHash!))
            .Returns(true);
        _passwordHasherMock
            .Setup(h => h.NeedsRehash(lockedUser.PasswordHash!))
            .Returns(false);
        _twoFactorChallengeServiceMock
            .Setup(s => s.CreateChallengeAsync(
                It.IsAny<User>(), command.IpAddress, command.UserAgent, It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("challenge"))
            .ReturnsAsync(new IssuedTwoFactorChallenge("challenge-token", null));

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.RequiresTwoFactor.Should().BeTrue();
        order.Should().Equal("challenge");
        _userRepositoryMock.Verify(
            r => r.ClearAutomaticLockAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _userRepositoryMock.Verify(
            r => r.RecordSuccessfulLoginAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_TimedAdministrativeLock_FamiliarSource_IsStillRefused()
    {
        // Arrange — an administrator locked the account for a day while it was
        // being brute-forced. Lock() zeroed the counter, so the timed expiry alone
        // must not make it read as automatic.
        var adminLocked = new User(
            id: Guid.NewGuid(),
            email: "incident-timed@example.com",
            normalizedEmail: "INCIDENT-TIMED@EXAMPLE.COM",
            passwordHash: "TestPasswordHash",
            firstName: "Test",
            lastName: "User",
            displayName: null,
            phoneNumber: null,
            status: UserStatus.Locked,
            emailConfirmed: true,
            phoneConfirmed: false,
            twoFactorEnabled: false,
            failedLoginAttempts: 0,
            lockoutEnd: DateTime.UtcNow.AddHours(24),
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

        var command = CreateCommand(email: adminLocked.Email, deviceId: "known-device");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(adminLocked.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(adminLocked);
        _loginAttemptRepositoryMock
            .Setup(r => r.HasSucceededFromAsync(
                It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.AccountLockedUntil");
        _passwordHasherMock.Verify(
            h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never);
    }

    private static User CreateAutomaticallyLockedUser(string email, bool twoFactorEnabled = false) => new(
        id: Guid.NewGuid(),
        email: email,
        normalizedEmail: email.ToUpperInvariant(),
        passwordHash: "TestPasswordHash",
        firstName: "Test",
        lastName: "User",
        displayName: null,
        phoneNumber: null,
        status: UserStatus.Locked,
        emailConfirmed: true,
        phoneConfirmed: false,
        twoFactorEnabled: twoFactorEnabled,
        failedLoginAttempts: 5,
        lockoutEnd: DateTime.UtcNow.AddMinutes(15),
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

    [Fact]
    public async Task Handle_ExternalOnlyUser_NullPasswordHash_ReturnsInvalidCredentials()
    {
        // Arrange
        var user = new User(
            id: Guid.NewGuid(),
            email: "external@example.com",
            normalizedEmail: "EXTERNAL@EXAMPLE.COM",
            passwordHash: null!,
            firstName: "External",
            lastName: "User",
            displayName: null,
            phoneNumber: null,
            status: UserStatus.Active,
            emailConfirmed: true,
            phoneConfirmed: false,
            twoFactorEnabled: false,
            failedLoginAttempts: 0,
            lockoutEnd: null,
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

        var command = CreateCommand(email: user.Email);

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.InvalidCredentials");
    }

    [Fact]
    public async Task Handle_WrongPassword_RecordsFailedLoginAndReturnsInvalidCredentials()
    {
        // Arrange
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email, password: "WrongPassword!");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("WrongPassword!", user.PasswordHash!))
            .Returns(false);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.InvalidCredentials");

        // One statement counts it, with the limits as normalized: the hard limit
        // (100 by default) and the timed-lock threshold.
        _userRepositoryMock.Verify(
            r => r.RecordFailedLoginAsync(
                user.Id,
                100,
                _passwordSettings.MaxFailedAttempts,
                _passwordSettings.LockoutDuration,
                It.IsAny<CancellationToken>()),
            Times.Once);

        VerifyFailureRecorded("Invalid password", Times.Once());
    }

    [Fact]
    public async Task Handle_UnconfirmedEmail_ReturnsEmailNotConfirmedError()
    {
        // Arrange
        var user = TestHelpers.CreateUser(emailConfirmed: false);
        var command = CreateCommand(email: user.Email);

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(true);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.EmailNotConfirmed");
    }

    [Fact]
    public async Task Handle_NeedsRehash_RehashesPasswordAndContinues()
    {
        // Arrange
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email);
        var loginResponse = CreateLoginResponse();

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(true);

        _passwordHasherMock
            .Setup(h => h.NeedsRehash(user.PasswordHash!))
            .Returns(true);

        _passwordHasherMock
            .Setup(h => h.HashPassword(command.Password))
            .Returns("NewRehashValue");

        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();

        // X12 PR B: the same password re-hashed is not a password change. The
        // change stamp opens the administrator's reset of a hard-locked second
        // factor, and this sign-in has proved only the password.
        _userRepositoryMock.Verify(
            r => r.RehashPasswordAsync(user.Id, user.PasswordHash!, "NewRehashValue", It.IsAny<CancellationToken>()),
            Times.Once,
            "written only over the hash the sign-in verified");
        _userRepositoryMock.Verify(
            r => r.ChangePasswordAsync(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<SessionEnding?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// OI-329 Q6: a rehash that throws never fails a sign-in its password proved. The stored hash stays, so the
    /// next sign-in rehashes again, and the failure is logged at Warning.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the rehash's failure thrown.</remarks>
    [Fact]
    public async Task Handle_ARehashThatThrows_StillSignsIn_KeepsTheStoredHash_AndWarns()
    {
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email);
        var loginResponse = CreateLoginResponse();

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(true);
        _passwordHasherMock
            .Setup(h => h.NeedsRehash(user.PasswordHash!))
            .Returns(true);
        _passwordHasherMock
            .Setup(h => h.HashPassword(command.Password))
            .Throws(new InvalidOperationException("the hash could not be computed"));
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        var result = (await FluentActions.Awaiting(() => _handler.Handle(command, CancellationToken.None))
            .Should().NotThrowAsync("a rehash that fails never fails the sign-in")).Subject;

        result.IsError.Should().BeFalse("the password was right, and a rehash is housekeeping");
        result.Value.Should().BeSameAs(loginResponse);
        _userRepositoryMock.Verify(
            r => r.RehashPasswordAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "the stored hash stays, and the next sign-in rehashes");
        _loggerMock.Verify(
            logger => logger.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<InvalidOperationException>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    /// <summary>
    /// OI-329 F9: the rehash's write is best effort too. When storing the new hash throws, the sign-in its password
    /// proved goes on, with a Warning; the stored hash stays, and the next sign-in rehashes again.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the write's failure thrown.</remarks>
    [Fact]
    public async Task Handle_ARehashWriteThatThrows_StillSignsIn_AndWarns()
    {
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email);
        var loginResponse = CreateLoginResponse();

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(true);
        _passwordHasherMock
            .Setup(h => h.NeedsRehash(user.PasswordHash!))
            .Returns(true);
        _passwordHasherMock
            .Setup(h => h.HashPassword(command.Password))
            .Returns("NewRehashValue");
        _userRepositoryMock
            .Setup(r => r.RehashPasswordAsync(user.Id, user.PasswordHash!, "NewRehashValue", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the write failed"));
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        var result = (await FluentActions.Awaiting(() => _handler.Handle(command, CancellationToken.None))
            .Should().NotThrowAsync("a rehash whose write fails never fails the sign-in")).Subject;

        result.Value.Should().BeSameAs(loginResponse);
        _loggerMock.Verify(
            logger => logger.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<InvalidOperationException>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    /// <summary>
    /// OI-329 F12: the caller's own cancellation while the new hash is stored is thrown, never taken for a failed
    /// write. The sign-in ends as that cancellation, and it does not go on to issue anything.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the write's catch without its filter, so the sign-in goes on.</remarks>
    [Fact]
    public async Task Handle_TheCallerCancelsWhileTheRehashIsStored_EndsAsTheCancellation()
    {
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email);
        using var leaving = new CancellationTokenSource();

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(true);
        _passwordHasherMock
            .Setup(h => h.NeedsRehash(user.PasswordHash!))
            .Returns(true);
        _passwordHasherMock
            .Setup(h => h.HashPassword(command.Password))
            .Returns("NewRehashValue");
        _userRepositoryMock
            .Setup(r => r.RehashPasswordAsync(user.Id, user.PasswordHash!, "NewRehashValue", It.IsAny<CancellationToken>()))
            .Returns((Guid _, string _, string _, CancellationToken cancellationToken) =>
            {
                leaving.Cancel();
                return Task.FromCanceled(cancellationToken);
            });
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        await FluentActions.Awaiting(() => _handler.Handle(command, leaving.Token))
            .Should().ThrowAsync<OperationCanceledException>("the caller left: a cancellation is thrown, never logged as a failed write");

        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never,
            "the sign-in does not go on");
    }

    /// <summary>
    /// OI-329 Q4 and T4: a sign-in the Argon2id gate refuses never reaches this handler, through a real container and
    /// the gate's real behavior: no account read, no sign-in attempt recorded, no step towards a lock. With a permit
    /// free, the same wrong password is checked, and recorded as one.
    /// </summary>
    [Fact]
    public async Task Handle_RefusedByTheArgon2idGate_RecordsNoAttempt_AndTakesNoLockStep()
    {
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(false);
        await using var gate = await FullArgon2idGate.CreateAsync();
        var refusal = new RecordingCapacityRefusal();
        await using var pipeline = Argon2idGatePipeline.Over(gate.Gate, refusal, _handler);
        var sender = pipeline.GetRequiredService<ISender>();

        var refused = await sender.Send(command);

        refused.FirstError.Code.Should().Be(UserErrors.AccountLockedUntil(null).Code);
        refusal.Refusals.Should().Be(1);
        _userRepositoryMock.Verify(r => r.GetByEmailAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _loginAttemptRepositoryMock.Invocations.Should().BeEmpty("no sign-in attempt is recorded");
        _passwordHasherMock.Verify(h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>()), Times.Never);

        await gate.OpenAsync();
        (await sender.Send(command)).FirstError.Should().Be(UserErrors.InvalidCredentials, "with a permit free, the password is checked");
        _loginAttemptRepositoryMock.Invocations.Should().NotBeEmpty("the wrong password is recorded");
    }

    [Fact]
    public async Task Handle_ValidLogin_CallsRecordSuccessfulLoginOnEntity()
    {
        // Arrange
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email, ipAddress: "10.0.0.1", userAgent: "Chrome/120");
        var loginResponse = CreateLoginResponse();

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(true);

        _passwordHasherMock
            .Setup(h => h.NeedsRehash(user.PasswordHash!))
            .Returns(false);

        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        user.LastLoginAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Handle_ValidLogin_DispatchesDomainEvents()
    {
        // Arrange
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email);
        var loginResponse = CreateLoginResponse();

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(true);

        _passwordHasherMock
            .Setup(h => h.NeedsRehash(user.PasswordHash!))
            .Returns(false);

        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert
        _eventDispatcherMock.Verify(
            d => d.DispatchEventsAsync(user, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_ValidLogin_PassesTheUserAgentAndDeviceIdSeparately()
    {
        // Arrange
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email, userAgent: "Chrome/120", deviceId: "device-123");
        var loginResponse = CreateLoginResponse();

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(true);

        _passwordHasherMock
            .Setup(h => h.NeedsRehash(user.PasswordHash!))
            .Returns(false);

        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(
                user,
                command.IpAddress,
                // Two arguments, not one concatenated string: the combined form
                // used to overflow the UserAgent column and cost the session row.
                "Chrome/120",
                "device-123",
                AuthenticationMethods.Password,
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();

        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(
                user,
                command.IpAddress,
                // Two arguments, not one concatenated string: the combined form
                // used to overflow the UserAgent column and cost the session row.
                "Chrome/120",
                "device-123",
                AuthenticationMethods.Password,
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_CancellationTokenPropagated_PassesToDependencies()
    {
        // Arrange
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email);
        var loginResponse = CreateLoginResponse();
        var cts = new CancellationTokenSource();
        var token = cts.Token;

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, token))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(true);

        _passwordHasherMock
            .Setup(h => h.NeedsRehash(user.PasswordHash!))
            .Returns(false);

        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), token, It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        // Act
        var result = await _handler.Handle(command, token);

        // Assert
        result.IsError.Should().BeFalse();

        _userRepositoryMock.Verify(r => r.GetByEmailAsync(user.Email, token), Times.Once);
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), token, It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Once);
        _eventDispatcherMock.Verify(
            d => d.DispatchEventsAsync(user, CancellationToken.None),
            Times.Once,
            "the sign-in is saved by then, so its event no longer depends on the caller (OI-341)");
    }

    [Fact]
    public async Task Handle_TwoFactorEnabled_ReturnsChallengeWithoutTokens()
    {
        // Arrange
        var user = TestHelpers.CreateUser(twoFactorEnabled: true);
        var command = CreateCommand(email: user.Email);

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(true);

        _passwordHasherMock
            .Setup(h => h.NeedsRehash(user.PasswordHash!))
            .Returns(false);

        _twoFactorChallengeServiceMock
            .Setup(s => s.CreateChallengeAsync(
                user, command.IpAddress, command.UserAgent, It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IssuedTwoFactorChallenge("challenge-token", ["email", "recovery"], new EmailCodeSent(new DateTime(2026, 10, 26, 12, 10, 0, DateTimeKind.Utc), "p****n@example.com", 2)));

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.RequiresTwoFactor.Should().BeTrue();
        result.Value.TwoFactorChallengeToken.Should().Be("challenge-token");
        result.Value.Token.Should().BeNull();
        result.Value.User.Should().BeNull();
        // D-243: where the code went rides out with the challenge (review of #108, F4).
        result.Value.TwoFactorMethods.Should().Equal("email", "recovery");
        result.Value.TwoFactorEmailCode.Should().Be(
            new Auth.Application.Features.Authentication.SendSignInEmailCode.SignInEmailCodeResponse(
                new DateTime(2026, 10, 26, 12, 10, 0, DateTimeKind.Utc), "p****n@example.com", 2));
    }

    /// <summary>
    /// Asserts the exact row this handler wrote, not merely that it wrote one.
    /// The loose <c>It.IsAny&lt;LoginAttempt&gt;()</c> form this replaces is how the
    /// two-factor gate shipped for months recording a success as a failure: the
    /// assertion passed for any outcome and any reason.
    /// </summary>
    private void VerifyFailureRecorded(string expectedReason, Times times) =>
        _loginAttemptRepositoryMock.Verify(
            r => r.CreateAsync(
                It.Is<LoginAttempt>(a =>
                    !a.IsSuccess &&
                    a.FailureReason == expectedReason &&
                    a.TwoFactorChallengeId == null),
                It.IsAny<CancellationToken>()),
            times);

    [Fact]
    public async Task Handle_TwoFactorEnabled_RecordsNoAttemptOfItsOwn()
    {
        // Arrange
        var user = TestHelpers.CreateUser(twoFactorEnabled: true);
        var command = CreateCommand(email: user.Email);

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!))
            .Returns(true);

        _passwordHasherMock
            .Setup(h => h.NeedsRehash(user.PasswordHash!))
            .Returns(false);

        _twoFactorChallengeServiceMock
            .Setup(s => s.CreateChallengeAsync(
                user, command.IpAddress, command.UserAgent, It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IssuedTwoFactorChallenge("challenge-token", null));

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never);
        user.LastLoginAt.Should().BeNull();

        // The ceremony's row belongs to the challenge service, which opens it as
        // part of issuing the challenge. This handler writing one too is exactly
        // the defect: it produced a second row, marked failed, on every clean
        // two-factor sign-in.
        _loginAttemptRepositoryMock.Verify(
            r => r.CreateAsync(It.IsAny<LoginAttempt>(), It.IsAny<CancellationToken>()),
            Times.Never);

        _twoFactorChallengeServiceMock.Verify(
            s => s.CreateChallengeAsync(
                user, command.IpAddress, command.UserAgent, It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_UserNotFound_DoesNotCallPasswordHasher()
    {
        // Arrange
        var command = CreateCommand(email: "notfound@example.com");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(command.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert
        _passwordHasherMock.Verify(
            h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WrongPassword_DoesNotBuildLoginResponse()
    {
        // Arrange
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email, password: "WrongPass!");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("WrongPass!", user.PasswordHash!))
            .Returns(false);

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never);
    }

    private void VerifyBuiltWith(bool persistent) =>
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(
                It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(),
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                persistent, It.IsAny<Guid?>()),
            Times.Once);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handle_PassesStaySignedIn_ToTheBuilder_AndAbsentIsABrowserSession(bool ticked)
    {
        // OI-154: the handler is the link from the request to the IdP session's
        // lifetime. Unticked is the command's default (absent), never a guess.
        var user = TestHelpers.CreateUser();
        var command = ticked ? CreateCommand(email: user.Email) with { StaySignedIn = true } : CreateCommand(email: user.Email);
        _userRepositoryMock.Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _passwordHasherMock.Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!)).Returns(true);
        _passwordHasherMock.Setup(h => h.NeedsRehash(user.PasswordHash!)).Returns(false);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(
                It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(),
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        var result = await _handler.Handle(command, CancellationToken.None);

        result.IsError.Should().BeFalse();
        VerifyBuiltWith(persistent: ticked);
    }

    // ── S20 PR B, D-S20-4 (ii-s): an administrator whose only usable factor is a passkey ──

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_PasskeyOnlyAdministrator_ReturnsPasskeyRequiredAndChangesNothing(bool secondFactorOn)
    {
        // After the password and before the second step or any token: no challenge, no
        // sign-in row, no session, no lock lifted, no event. With the second factor on, it is
        // the emailed code (S24), which is no qualifying factor.
        var user = TestHelpers.CreateUser(twoFactorEnabled: secondFactorOn);
        var command = CreateCommand(email: user.Email);
        GivenTheRightPassword(user, command);

        var result = await HandlerWith(TestHelpers.PasskeyOnlyAdministratorRuleOn(
                new QualifyingSecondFactors(Totp: false, Passkey: true), holdsPlatformAuthority: true))
            .Handle(command, CancellationToken.None);

        result.FirstError.Code.Should().Be(AuthErrors.PasskeyRequired.Code);
        _twoFactorChallengeServiceMock.Verify(s => s.CreateChallengeAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()), Times.Never);
        _loginAttemptRepositoryMock.Verify(r => r.CreateAsync(It.IsAny<LoginAttempt>(), It.IsAny<CancellationToken>()), Times.Never);
        _loginResponseBuilderMock.Verify(b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()), Times.Never);
        _eventDispatcherMock.Verify(d => d.DispatchEventsAsync(It.IsAny<AggregateRoot>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// REVIEW 151 F5: after its own proof. A wrong password is answered as any wrong password and
    /// counted, and the rule is never asked: a refusal above the password check would tell anyone
    /// who knows the address that the account is a passkey-only administrator.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the refusal moved above the password check.</remarks>
    [Fact]
    public async Task Handle_PasskeyOnlyAdministrator_WithAWrongPassword_IsAnsweredAsAnyWrongPassword_AndTheRuleIsNotAsked()
    {
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email, password: "WrongPassword!");
        _userRepositoryMock.Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _passwordHasherMock.Setup(h => h.VerifyPassword("WrongPassword!", user.PasswordHash!)).Returns(false);
        var factors = new Mock<ITwoFactorStateStore>();
        factors.Setup(s => s.GetQualifyingFactorsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QualifyingSecondFactors(Totp: false, Passkey: true));

        var result = await HandlerWith(TestHelpers.PasskeyOnlyAdministratorRuleOver(factors, holdsPlatformAuthority: true))
            .Handle(command, CancellationToken.None);

        result.FirstError.Code.Should().Be(UserErrors.InvalidCredentials.Code, "not Auth.PasskeyRequired");
        VerifyFailureRecorded("Invalid password", Times.Once());
        factors.Verify(s => s.GetQualifyingFactorsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "the rule is asked only after the password proved the person");
    }

    public static TheoryData<string, bool, bool> AccountsThatSignInAsBefore => new()
    {
        // Because, the app, platform permission.
        { "an administrator with the app as well", true, true },
        { "a passkey-only account without platform permission", false, false },
    };

    [Theory]
    [MemberData(nameof(AccountsThatSignInAsBefore))]
    public async Task Handle_AnyOtherAccountWhilePasskeysRun_SignsInAsBefore(string because, bool app, bool administrator)
    {
        var user = TestHelpers.CreateUser();
        var command = CreateCommand(email: user.Email);
        GivenTheRightPassword(user, command);
        _loginResponseBuilderMock.Setup(b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>())).ReturnsAsync(CreateLoginResponse());

        var result = await HandlerWith(TestHelpers.PasskeyOnlyAdministratorRuleOn(
                new QualifyingSecondFactors(Totp: app, Passkey: true), administrator))
            .Handle(command, CancellationToken.None);

        result.IsError.Should().BeFalse(because);
        VerifyBuiltWith(persistent: false);
    }

    private void GivenTheRightPassword(User user, LoginCommand command)
    {
        _userRepositoryMock.Setup(r => r.GetByEmailAsync(user.Email, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _passwordHasherMock.Setup(h => h.VerifyPassword(command.Password, user.PasswordHash!)).Returns(true);
        _passwordHasherMock.Setup(h => h.NeedsRehash(user.PasswordHash!)).Returns(false);
    }
}
