using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Authentication.ExternalLogin;
using Auth.Application.Interfaces;
using Auth.Application.Configuration;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Primitives;
using Auth_API.Tests.Helpers;
using ErrorOr;
using Microsoft.Extensions.Logging;
using Auth.Domain.ValueObjects;

namespace Auth_API.Tests.Authentication.Commands;

public class ExternalLoginCommandHandlerTests
{
    private readonly Mock<IExternalAuthProviderFactory> _providerFactoryMock;
    private readonly Mock<IUserExternalLoginRepository> _externalLoginRepositoryMock;
    private readonly Mock<IUserRepository> _userRepositoryMock;
    private readonly Mock<IPermissionRepository> _permissionRepositoryMock;
    private readonly Mock<IAccountDeletionRequestRepository> _accountDeletionRequestRepositoryMock;
    private readonly Mock<IAccountDeletionTombstoneRepository> _tombstoneRepositoryMock;
    private readonly List<IExternalTokenLifecycle> _tokenLifecycles = [];
    private readonly Mock<IPerUserCryptoService> _perUserCryptoMock = new();
    private readonly Mock<IExternalAvatarImporter> _avatarImporterMock;
    private readonly Mock<IPersonalOrganizationCreator> _personalOrgCreatorMock;
    private readonly Mock<ILoginResponseBuilder> _loginResponseBuilderMock;
    private readonly Mock<ITwoFactorChallengeService> _twoFactorChallengeServiceMock;
    private readonly Mock<IDomainEventDispatcher> _eventDispatcherMock;
    private readonly List<IDomainEvent> _dispatchedEvents = [];
    private readonly Mock<ILogger<ExternalLoginCommandHandler>> _loggerMock;
    private readonly SignInAllowanceSpy _signInAllowance = new();
    private readonly Mock<IExternalAuthProvider> _providerMock;
    private readonly Mock<ILoginAttemptRepository> _loginAttemptRepositoryMock = new();
    private readonly ExternalLoginCommandHandler _handler;

    public ExternalLoginCommandHandlerTests()
    {
        _providerFactoryMock = new Mock<IExternalAuthProviderFactory>();
        _externalLoginRepositoryMock = new Mock<IUserExternalLoginRepository>();
        _userRepositoryMock = new Mock<IUserRepository>();
        _permissionRepositoryMock = new Mock<IPermissionRepository>();
        _permissionRepositoryMock
            .Setup(r => r.GetUserEffectivePermissionsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _accountDeletionRequestRepositoryMock = new Mock<IAccountDeletionRequestRepository>();
        _tombstoneRepositoryMock = new Mock<IAccountDeletionTombstoneRepository>();
        _avatarImporterMock = new Mock<IExternalAvatarImporter>();
        _personalOrgCreatorMock = new Mock<IPersonalOrganizationCreator>();
        _loginResponseBuilderMock = new Mock<ILoginResponseBuilder>();
        _twoFactorChallengeServiceMock = new Mock<ITwoFactorChallengeService>();
        _eventDispatcherMock = new Mock<IDomainEventDispatcher>();
        // Mirrors the real dispatcher: drain, then CLEAR. The clear is not incidental - this
        // handler now dispatches twice on a linking sign-in, and a mock that only drained would
        // report the link event twice and hide a genuine double-publish if one ever appeared.
        _eventDispatcherMock
            .Setup(d => d.DispatchEventsAsync(It.IsAny<AggregateRoot>(), It.IsAny<CancellationToken>()))
            .Callback<AggregateRoot, CancellationToken>((aggregate, _) =>
            {
                _dispatchedEvents.AddRange(aggregate.DomainEvents);
                aggregate.ClearDomainEvents();
            })
            .Returns(Task.CompletedTask);
        _loggerMock = new Mock<ILogger<ExternalLoginCommandHandler>>();
        _providerMock = new Mock<IExternalAuthProvider>();
        _providerMock.Setup(p => p.ProviderName).Returns("google");

        _handler = new ExternalLoginCommandHandler(
            _providerFactoryMock.Object,
            _externalLoginRepositoryMock.Object,
            _userRepositoryMock.Object,
            _permissionRepositoryMock.Object,
            _accountDeletionRequestRepositoryMock.Object,
            new Auth.Application.Features.Users.Common.IdentifierReservationGuard(
                _tombstoneRepositoryMock.Object, new Mock<IIdentifierHasher>().Object),
            _tokenLifecycles,
            _perUserCryptoMock.Object,
            _avatarImporterMock.Object,
            _personalOrgCreatorMock.Object,
            new Mock<IPendingRegistrationConsumer>().Object,
            _loginResponseBuilderMock.Object,
            _twoFactorChallengeServiceMock.Object,
            TestHelpers.CreateExternalNonceGuard(),
            _eventDispatcherMock.Object,
            _loginAttemptRepositoryMock.Object,
            TestHelpers.CreateAccountLockout(_userRepositoryMock.Object),
            TestHelpers.PasskeyOnlyAdministratorRuleOff(),
            TestHelpers.CreateOptions(new RegistrationSettings()),
            _signInAllowance,
            _loggerMock.Object);
    }

    private static ExternalLoginCommand CreateCommand(
        string provider = "google",
        string idToken = "valid-id-token",
        string? nonce = TestHelpers.IssuedExternalNonce,
        bool createOrganization = false,
        string? ipAddress = "127.0.0.1",
        string? userAgent = "TestAgent/1.0",
        string? deviceId = null,
        string? nonceCookie = TestHelpers.IssuedExternalNonceCookie)
        => new(provider, idToken, nonce, createOrganization, ipAddress, userAgent, deviceId, NonceCookie: nonceCookie);

    private const string ProviderPictureUrl = "https://lh3.googleusercontent.com/a/picture";

    private static ExternalUserInfo CreateExternalUserInfo(
        string email = "external@test.com",
        bool emailVerified = true,
        string? pictureUrl = ProviderPictureUrl)
        => new("provider-user-123", email, "External", "User", "External User", pictureUrl, emailVerified);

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
            Email = "external@test.com",
            FirstName = "External",
            LastName = "User"
        }
    };

    /// <summary>
    /// A handler whose personal-organization step is the real creator, over the
    /// given repositories and organization settings.
    /// </summary>
    private ExternalLoginCommandHandler CreateHandlerWithRealOrganizationCreator(
        OrganizationSettings settings, IOrganizationRepository organizations, IRoleRepository roles)
        => new(
            _providerFactoryMock.Object,
            _externalLoginRepositoryMock.Object,
            _userRepositoryMock.Object,
            _permissionRepositoryMock.Object,
            _accountDeletionRequestRepositoryMock.Object,
            new Auth.Application.Features.Users.Common.IdentifierReservationGuard(
                _tombstoneRepositoryMock.Object, new Mock<IIdentifierHasher>().Object),
            _tokenLifecycles,
            _perUserCryptoMock.Object,
            _avatarImporterMock.Object,
            new PersonalOrganizationCreator(
                organizations, roles, TestHelpers.CreateOptions(settings),
                new Mock<ILogger<PersonalOrganizationCreator>>().Object),
            new Mock<IPendingRegistrationConsumer>().Object,
            _loginResponseBuilderMock.Object,
            _twoFactorChallengeServiceMock.Object,
            TestHelpers.CreateExternalNonceGuard(),
            _eventDispatcherMock.Object,
            _loginAttemptRepositoryMock.Object,
            TestHelpers.CreateAccountLockout(_userRepositoryMock.Object),
            TestHelpers.PasskeyOnlyAdministratorRuleOff(),
            TestHelpers.CreateOptions(new RegistrationSettings()),
            _signInAllowance,
            _loggerMock.Object);

    /// <summary>
    /// A handler for a server that does not create accounts from providers.
    /// </summary>
    private ExternalLoginCommandHandler CreateHandlerRefusingProvisioning()
        => new(
            _providerFactoryMock.Object,
            _externalLoginRepositoryMock.Object,
            _userRepositoryMock.Object,
            _permissionRepositoryMock.Object,
            _accountDeletionRequestRepositoryMock.Object,
            new Auth.Application.Features.Users.Common.IdentifierReservationGuard(
                _tombstoneRepositoryMock.Object, new Mock<IIdentifierHasher>().Object),
            _tokenLifecycles,
            _perUserCryptoMock.Object,
            _avatarImporterMock.Object,
            _personalOrgCreatorMock.Object,
            new Mock<IPendingRegistrationConsumer>().Object,
            _loginResponseBuilderMock.Object,
            _twoFactorChallengeServiceMock.Object,
            TestHelpers.CreateExternalNonceGuard(),
            _eventDispatcherMock.Object,
            _loginAttemptRepositoryMock.Object,
            TestHelpers.CreateAccountLockout(_userRepositoryMock.Object),
            TestHelpers.PasskeyOnlyAdministratorRuleOff(),
            TestHelpers.CreateOptions(new RegistrationSettings { AllowExternalProvisioning = false }),
            _signInAllowance,
            _loggerMock.Object);

    [Fact]
    public async Task Handle_NonceRequired_WithoutCookie_IsRejectedBeforeTheTokenIsEvenLookedAt()
    {
        // Order matters and is asserted: a value the caller invented says nothing
        // about the token, so there is no reason to spend a signature validation
        // — or a round trip to the provider's key endpoint — establishing that a
        // replayed token is genuine. It always was.
        _providerFactoryMock.Setup(f => f.GetProvider("google")).Returns(_providerMock.Object);

        var result = await _handler.Handle(
            CreateCommand(nonce: "locally-invented", nonceCookie: null), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("ExternalAuth.NonceRequired");
        _providerMock.Verify(
            p => p.ValidateTokenAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
        // S10 T-1: the guard writes the one rejection line; the handler adds none.
        _loggerMock.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_NonceRequired_WithMatchingCookie_ProceedsToTheProvider()
    {
        _providerFactoryMock.Setup(f => f.GetProvider("google")).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync("valid-id-token", "issued-nonce", It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateExternalUserInfo());
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync("google", "provider-user-123", It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("external@test.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUser(email: "external@test.com"));
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(
                It.IsAny<Auth.Domain.Entities.User>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), true, null, null, It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        var command = CreateCommand(nonce: "issued-nonce") with { NonceCookie = "hash:issued-nonce" };
        var result = await _handler.Handle(command, CancellationToken.None);

        result.IsError.Should().BeFalse();
        _providerMock.Verify(
            p => p.ValidateTokenAsync("valid-id-token", "issued-nonce", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_NonceRequired_CookieFromAnotherBrowser_IsRejected()
    {
        // The replayed-token case end to end: the stolen token's nonce belongs to
        // the victim's browser, and the cookie in the caller's browser vouches
        // for a different one.
        _providerFactoryMock.Setup(f => f.GetProvider("google")).Returns(_providerMock.Object);

        var command = CreateCommand(nonce: "victims-nonce") with { NonceCookie = "hash:attackers-nonce" };
        var result = await _handler.Handle(command, CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("ExternalAuth.NonceRequired");
    }

    [Fact]
    public async Task Handle_TimedLock_FamiliarDevice_SignsInAndLiftsNothing()
    {
        // Arrange — locked by strangers' wrong passwords; the provider has vouched
        // for this person and the device holds a live session, so the lock is not
        // theirs. Admitted, but a provider proves nothing about the password, so
        // the lock and the count stay (owner decision G8).
        var lockedUser = CreateLockedUser(failedLoginAttempts: 5, lockoutEnd: DateTime.UtcNow.AddMinutes(15));

        _providerFactoryMock.Setup(f => f.GetProvider("google")).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync("valid-id-token", TestHelpers.IssuedExternalNonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateExternalUserInfo());
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync("google", "provider-user-123", It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("external@test.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(lockedUser);
        _loginAttemptRepositoryMock
            .Setup(r => r.HasSucceededFromAsync(
                lockedUser.Id, It.IsAny<string?>(), "known-device", It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(
                It.IsAny<Auth.Domain.Entities.User>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), true, null, null, It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        // Act
        var result = await _handler.Handle(CreateCommand(deviceId: "known-device"), CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(
                lockedUser, It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<string?>(), AuthenticationMethods.ExternalIdentity, false, It.IsAny<CancellationToken>(), true, null, null, It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Once);
        _userRepositoryMock.Verify(
            r => r.ClearAutomaticLockAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _userRepositoryMock.Verify(
            r => r.RepairLapsedLockAsync(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_HardLock_FamiliarDevice_IsRefusedWithTheResetItNeeds()
    {
        // Arrange — the consecutive-failure limit was reached (no expiry, count at
        // the limit). The password is under attack; a provider session is not the
        // rebind the limit asks for, so even the owner's own device is refused and
        // told the way out.
        var hardLocked = CreateLockedUser(failedLoginAttempts: 100, lockoutEnd: null);

        _providerFactoryMock.Setup(f => f.GetProvider("google")).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync("valid-id-token", TestHelpers.IssuedExternalNonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateExternalUserInfo());
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync("google", "provider-user-123", It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("external@test.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(hardLocked);
        _loginAttemptRepositoryMock
            .Setup(r => r.HasSucceededFromAsync(
                It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _handler.Handle(CreateCommand(deviceId: "known-device"), CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.AccountLockedResetRequired");
        result.FirstError.Type.Should().Be(ErrorOr.ErrorType.Forbidden);
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(
                It.IsAny<Auth.Domain.Entities.User>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_LockedAccount_UnfamiliarDevice_IsRefused()
    {
        // Arrange — same lock, a device the account has never used
        var lockedUser = CreateLockedUser(failedLoginAttempts: 5, lockoutEnd: DateTime.UtcNow.AddMinutes(15));

        _providerFactoryMock.Setup(f => f.GetProvider("google")).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync("valid-id-token", TestHelpers.IssuedExternalNonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateExternalUserInfo());
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync("google", "provider-user-123", It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("external@test.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(lockedUser);

        // Act
        var result = await _handler.Handle(CreateCommand(deviceId: "new-device"), CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.AccountLockedUntil");
        _userRepositoryMock.Verify(
            r => r.RecordSuccessfulLoginAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_LapsedLock_LockedAgainBeforeTheRepair_IsJudgedAsItIsNow()
    {
        // Review 64 F10: the lock lapsed, but a concurrent failure locked the row
        // again before the repair (which then matched nothing). The re-read shows
        // the timed lock, and a stranger's provider sign-in is refused.
        var lapsed = CreateLockedUser(failedLoginAttempts: 5, lockoutEnd: DateTime.UtcNow.AddMinutes(-1));
        ArrangeProviderSignIn(lapsed);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(lapsed.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateLockedUser(failedLoginAttempts: 10, lockoutEnd: DateTime.UtcNow.AddMinutes(15), id: lapsed.Id));

        var result = await _handler.Handle(CreateCommand(deviceId: "new-device"), CancellationToken.None);

        result.FirstError.Code.Should().Be("User.AccountLockedUntil");
        _userRepositoryMock.Verify(
            r => r.RepairLapsedLockAsync(lapsed.Id, false, It.IsAny<CancellationToken>()), Times.Once);
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(
                It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_LapsedLock_AccountGoneBeforeTheReread_IsRefusedNotThrown()
    {
        // A row deleted between the read and the re-read used to be dereferenced
        // with '!' and answer 500.
        var lapsed = CreateLockedUser(failedLoginAttempts: 5, lockoutEnd: DateTime.UtcNow.AddMinutes(-1));
        ArrangeProviderSignIn(lapsed);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(lapsed.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.FirstError.Code.Should().Be("User.InvalidCredentials");
    }

    private void ArrangeProviderSignIn(User user)
    {
        _providerFactoryMock.Setup(f => f.GetProvider("google")).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync("valid-id-token", TestHelpers.IssuedExternalNonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateExternalUserInfo());
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync("google", "provider-user-123", It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("external@test.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(
                It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());
    }

    private static User CreateLockedUser(int failedLoginAttempts, DateTime? lockoutEnd, Guid? id = null) => new(
        id: id ?? Guid.NewGuid(),
        email: "external@test.com",
        normalizedEmail: "EXTERNAL@TEST.COM",
        passwordHash: null,
        firstName: "External",
        lastName: "User",
        displayName: null,
        phoneNumber: null,
        status: UserStatus.Locked,
        emailConfirmed: true,
        phoneConfirmed: false,
        twoFactorEnabled: false,
        failedLoginAttempts: failedLoginAttempts,
        lockoutEnd: lockoutEnd,
        lastLoginAt: null,
        passwordChangedAt: null,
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
    public async Task Handle_AdministrativelyLockedAccount_FamiliarDevice_IsStillRefused()
    {
        // Arrange — an administrator's lock: no expiry, counter untouched. A
        // provider token from a familiar device does not open that door.
        var adminLocked = CreateLockedUser(failedLoginAttempts: 0, lockoutEnd: null);

        _providerFactoryMock.Setup(f => f.GetProvider("google")).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync("valid-id-token", TestHelpers.IssuedExternalNonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateExternalUserInfo());
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync("google", "provider-user-123", It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("external@test.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(adminLocked);
        _loginAttemptRepositoryMock
            .Setup(r => r.HasSucceededFromAsync(
                It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _handler.Handle(CreateCommand(deviceId: "known-device"), CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.AccountLocked");
        _userRepositoryMock.Verify(
            r => r.RecordSuccessfulLoginAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_ProviderNotFound_ReturnsError()
    {
        // Arrange
        var command = CreateCommand(provider: "unsupported");
        _providerFactoryMock
            .Setup(f => f.GetProvider("unsupported"))
            .Returns((IExternalAuthProvider?)null);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_InvalidIdToken_ReturnsError()
    {
        // Arrange
        var command = CreateCommand();
        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Error.Validation("Token.Invalid", "Invalid token"));

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_UnverifiedEmail_ReturnsError()
    {
        // Arrange
        var command = CreateCommand();
        var externalUser = CreateExternalUserInfo(emailVerified: false);

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_ExistingExternalLogin_LogsInAndReturnsResponse()
    {
        // Arrange
        var command = CreateCommand();
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var externalUser = CreateExternalUserInfo();
        var externalLogin = TestHelpers.CreateUserExternalLogin(userId: userId);
        var loginResponse = CreateLoginResponse();

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalLogin);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(externalLogin.UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.Token!.AccessToken.Should().Be("access-token");
    }

    [Fact]
    public async Task Handle_ExistingAccount_KeepsItsOwnLanguage_WhateverThePageLanguage()
    {
        // Only a NEW account takes the language of the page it was created on. An
        // existing account's language is its owner's choice, and a sign-in from an
        // Arabic page leaves a French account French.
        var command = CreateCommand();
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId, preferredLanguage: "fr");
        var externalUser = CreateExternalUserInfo();
        var externalLogin = TestHelpers.CreateUserExternalLogin(userId: userId);

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalLogin);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(externalLogin.UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        var original = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ar");
        try
        {
            var result = await _handler.Handle(command, CancellationToken.None);

            result.IsError.Should().BeFalse();
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = original;
        }

        user.PreferredLanguage.Should().Be("fr");
        _userRepositoryMock.Verify(
            r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task Handle_TwoFactorEnabled_ReturnsChallengeWithoutTokens()
    {
        // Arrange
        var command = CreateCommand();
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId, twoFactorEnabled: true);
        var externalUser = CreateExternalUserInfo();
        var externalLogin = TestHelpers.CreateUserExternalLogin(userId: userId);

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalLogin);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(externalLogin.UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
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
        // The gate hands on where the code went (review of #108, F4).
        result.Value.TwoFactorEmailCode!.SendsRemaining.Should().Be(2);
        result.Value.Token.Should().BeNull();
        result.Value.User.Should().BeNull();

        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never);
        // The waiver was asked about this very provider answer, and refused.
        _twoFactorChallengeServiceMock.Verify(
            s => s.ProviderProvesMailboxAsync(user, externalUser, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// D-243 (OI-243 T5): an emailed-code account signing in through the provider that
    /// controls its own mailbox gets its session at once, recorded as the provider
    /// alone, and no challenge is opened. Whether it qualifies is
    /// <c>TwoFactorChallengeEmailCodeTests</c>' subject.
    /// </summary>
    [Fact]
    public async Task Handle_TwoFactorEnabled_WhenTheProviderProvesTheMailbox_SignsInWithoutAChallenge()
    {
        var command = CreateCommand();
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId, twoFactorEnabled: true);
        var externalUser = CreateExternalUserInfo() with { ControlsMailbox = true };
        var externalLogin = TestHelpers.CreateUserExternalLogin(userId: userId);

        _providerFactoryMock.Setup(f => f.GetProvider(command.Provider)).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalLogin);
        _userRepositoryMock.Setup(r => r.GetByIdAsync(externalLogin.UserId, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _twoFactorChallengeServiceMock
            .Setup(s => s.ProviderProvesMailboxAsync(user, externalUser, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        var result = await _handler.Handle(command, CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.RequiresTwoFactor.Should().BeFalse();
        result.Value.Token!.AccessToken.Should().Be("access-token");
        _twoFactorChallengeServiceMock.Verify(
            s => s.CreateChallengeAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), AuthenticationMethods.ExternalIdentity, false, It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Once);
    }

    /// <summary>
    /// Review of #108 (F1): a Google identity whose hd claim names the account's own
    /// domain, linked to an emailed-code account in this very request, proves Google
    /// runs the identity, not the mailbox. It meets the emailed code, sent to the
    /// account's mailbox, never a session. Through the real challenge service and the
    /// provider's real mapping of the token.
    /// </summary>
    [Fact]
    public async Task Handle_NewLink_HdMatchingTheAccountsDomain_OnAnEmailedCodeAccount_IsChallengedWithASend()
    {
        var command = CreateCommand();
        var user = TestHelpers.CreateUser(email: "person@example.com", twoFactorEnabled: true);
        var externalUser = Auth.Infrastructure.Authentication.GoogleAuthProvider.ToUserInfo(
            new Google.Apis.Auth.GoogleJsonWebSignature.Payload
            {
                Subject = "google-sub",
                Email = "person@example.com",
                EmailVerified = true,
                HostedDomain = "example.com",
            });

        _providerFactoryMock.Setup(f => f.GetProvider(command.Provider)).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock.Setup(r => r.GetByEmailAsync(externalUser.Email, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var store = new Mock<ITwoFactorStateStore>();
        store.Setup(s => s.GetSnapshotAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Auth_API.Tests.Helpers.EmailFactorFixtures.EmailRow(user.Id));
        var sender = new Mock<IEmailCodeSender>();
        sender.Setup(s => s.SendAsync(user, It.IsAny<TwoFactorChallenge>(), command.IpAddress, It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmailCodeSent(DateTime.UtcNow.AddMinutes(10), "p****n@example.com", 2));
        var jwt = new Mock<IJwtTokenService>();
        jwt.Setup(j => j.GenerateRefreshToken()).Returns("challenge-token");
        var challenges = new TwoFactorChallengeService(
            Mock.Of<ITwoFactorChallengeRepository>(),
            _loginAttemptRepositoryMock.Object,
            jwt.Object,
            new FakeCredentialHasher(),
            store.Object,
            TestHelpers.CreateOptions(new EmailSettings { Enabled = true }),
            sender.Object,
            TestHelpers.CreateSecondFactorLockout(),
            Mock.Of<ILogger<TwoFactorChallengeService>>());

        var result = await CreateHandlerWith(challenges).Handle(command, CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.RequiresTwoFactor.Should().BeTrue();
        result.Value.Token.Should().BeNull();
        result.Value.TwoFactorMethods.Should().Equal("email", "recovery");
        result.Value.TwoFactorEmailCode!.MaskedEmail.Should().Be("p****n@example.com");
        sender.Verify(s => s.SendAsync(user, It.IsAny<TwoFactorChallenge>(), command.IpAddress, It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Once);
        _externalLoginRepositoryMock.Verify(r => r.CreateAsync(It.IsAny<UserExternalLogin>(), It.IsAny<CancellationToken>()), Times.Once,
            "the link is new: written in this request, before the gate");
        _loginResponseBuilderMock.Verify(
            b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()),
            Times.Never);
    }

    /// <summary>The handler over the given challenge service, every other part as <c>_handler</c>.</summary>
    private ExternalLoginCommandHandler CreateHandlerWith(
        ITwoFactorChallengeService challenges, PasskeyOnlyAdministratorRule? passkeyOnlyAdministrator = null) => new(
        _providerFactoryMock.Object,
        _externalLoginRepositoryMock.Object,
        _userRepositoryMock.Object,
        _permissionRepositoryMock.Object,
        _accountDeletionRequestRepositoryMock.Object,
        new Auth.Application.Features.Users.Common.IdentifierReservationGuard(
            _tombstoneRepositoryMock.Object, new Mock<IIdentifierHasher>().Object),
        _tokenLifecycles,
        _perUserCryptoMock.Object,
        _avatarImporterMock.Object,
        _personalOrgCreatorMock.Object,
        new Mock<IPendingRegistrationConsumer>().Object,
        _loginResponseBuilderMock.Object,
        challenges,
        TestHelpers.CreateExternalNonceGuard(),
        _eventDispatcherMock.Object,
        _loginAttemptRepositoryMock.Object,
        TestHelpers.CreateAccountLockout(_userRepositoryMock.Object),
        passkeyOnlyAdministrator ?? TestHelpers.PasskeyOnlyAdministratorRuleOff(),
        TestHelpers.CreateOptions(new RegistrationSettings()),
        _signInAllowance,
        _loggerMock.Object);

    /// <summary>
    /// S20 PR B, D-S20-4 (ii-s): after the provider proved who the person is and the lock was
    /// judged, and before the second step or any token, an administrator whose only usable
    /// factor is a passkey is refused. Nothing is asked of the second factor, nothing is minted
    /// and no event is dispatched.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_PasskeyOnlyAdministrator_ReturnsPasskeyRequiredAndChangesNothing(bool secondFactorOn)
    {
        var command = CreateCommand();
        var user = TestHelpers.CreateUser(twoFactorEnabled: secondFactorOn);
        var externalUser = CreateExternalUserInfo();
        var externalLogin = TestHelpers.CreateUserExternalLogin(userId: user.Id);
        _providerFactoryMock.Setup(f => f.GetProvider(command.Provider)).Returns(_providerMock.Object);
        _providerMock.Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>())).ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalLogin);
        _userRepositoryMock.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var result = await CreateHandlerWith(_twoFactorChallengeServiceMock.Object, TestHelpers.PasskeyOnlyAdministratorRuleOn(
                new QualifyingSecondFactors(Totp: false, Passkey: true), holdsPlatformAuthority: true))
            .Handle(command, CancellationToken.None);

        result.FirstError.Code.Should().Be(AuthErrors.PasskeyRequired.Code);
        _twoFactorChallengeServiceMock.Verify(s => s.ProviderProvesMailboxAsync(It.IsAny<User>(), It.IsAny<ExternalUserInfo>(), It.IsAny<CancellationToken>()), Times.Never);
        _twoFactorChallengeServiceMock.Verify(s => s.CreateChallengeAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()), Times.Never);
        _loginResponseBuilderMock.Verify(b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()), Times.Never);
        _eventDispatcherMock.Verify(d => d.DispatchEventsAsync(It.IsAny<AggregateRoot>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_NewExternalUserNoExistingAccount_CreatesUserAndReturnsResponse()
    {
        // Arrange
        var command = CreateCommand();
        var externalUser = CreateExternalUserInfo();
        var loginResponse = CreateLoginResponse();

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(externalUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(It.IsAny<User>(), command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        _userRepositoryMock.Verify(
            r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Once());
        _externalLoginRepositoryMock.Verify(
            r => r.CreateAsync(It.IsAny<UserExternalLogin>(), It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Theory]
    [InlineData("ar", "ar")]
    [InlineData("fa", "fa")]
    [InlineData("de", "en")]
    public async Task Handle_NewUser_IsCreatedInTheRequestsLanguage(string requestCulture, string expectedLanguage)
    {
        // As a registration by email stores it: an account opened from an
        // application's Arabic pages gets its mail in Arabic. Before, every
        // provider account was created in English whatever the page said.
        var command = CreateCommand();
        var externalUser = CreateExternalUserInfo();
        User? created = null;

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(externalUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);
        _userRepositoryMock
            .Setup(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()))
            .Callback<User, CancellationToken>((user, _) => created = user)
            .ReturnsAsync((User user, CancellationToken _) => user);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(It.IsAny<User>(), command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        var original = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(requestCulture);
        try
        {
            var result = await _handler.Handle(command, CancellationToken.None);

            result.IsError.Should().BeFalse();
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = original;
        }

        created.Should().NotBeNull();
        created!.PreferredLanguage.Should().Be(expectedLanguage);
    }

    /// <summary>
    /// OI-357: the row is inserted as the entity stands, and the first sign-in is told apart by a row
    /// with no last sign-in. Deliberate break, verified red: the sign-in put on the entity first.
    /// </summary>
    [Fact]
    public async Task Handle_ForANewAccount_InsertsItWithNoSignInOnIt_SoItsFirstSignInIsKnownAsTheFirst()
    {
        var command = CreateCommand();
        var externalUser = CreateExternalUserInfo();
        User? created = null;
        DateTime? lastSignInAtInsert = null;

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _userRepositoryMock
            .Setup(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()))
            .Callback<User, CancellationToken>((user, _) => (created, lastSignInAtInsert) = (user, user.LastLoginAt))
            .ReturnsAsync((User user, CancellationToken _) => user);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(It.IsAny<User>(), command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        var result = await _handler.Handle(command, CancellationToken.None);

        result.IsError.Should().BeFalse();
        created.Should().NotBeNull();
        lastSignInAtInsert.Should().BeNull();
        created!.LastLoginAt.Should().NotBeNull("the sign-in is put on the entity after the insert");
    }

    [Fact]
    public async Task Handle_WhenProvisioningIsClosed_RefusesToCreateAnAccountForAnUnknownProviderIdentity()
    {
        // The second door. A valid Google token that matches nothing here is a
        // registration, not a sign-in, and a server that closed public sign-up
        // while leaving this open closed nothing at all.
        var command = CreateCommand();
        var externalUser = CreateExternalUserInfo();

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(externalUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var result = await CreateHandlerRefusingProvisioning().Handle(command, CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.ExternalRegistrationClosed");
        _userRepositoryMock.Verify(
            r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never());
        // The refusal precedes the avatar import: an outbound fetch made for a
        // caller who is about to be turned away is one the server pays for.
        _avatarImporterMock.Verify(
            i => i.TryImportAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task Handle_WhenProvisioningIsClosed_StillLinksAProviderToAnAccountThatAlreadyExists()
    {
        // Closing the door creates no accounts; it does not lock out the ones
        // already through it. An owner adding Google to the account they signed
        // up for with a password is not registering.
        var command = CreateCommand();
        var externalUser = CreateExternalUserInfo();
        var existingUser = TestHelpers.CreateUser(email: externalUser.Email);

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(externalUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingUser);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(It.IsAny<User>(), command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        var result = await CreateHandlerRefusingProvisioning().Handle(command, CancellationToken.None);

        result.IsError.Should().BeFalse();
        _userRepositoryMock.Verify(
            r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never());
        _externalLoginRepositoryMock.Verify(
            r => r.CreateAsync(It.IsAny<UserExternalLogin>(), It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_NewExternalLoginExistingUser_LinksProviderToExistingAccount()
    {
        // Arrange
        var command = CreateCommand();
        var userId = Guid.NewGuid();
        var existingUser = TestHelpers.CreateUser(id: userId, email: "external@test.com");
        var externalUser = CreateExternalUserInfo();
        var loginResponse = CreateLoginResponse();

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(externalUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingUser);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(existingUser, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        _userRepositoryMock.Verify(
            r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never());
        _externalLoginRepositoryMock.Verify(
            r => r.CreateAsync(It.IsAny<UserExternalLogin>(), It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_WithCreateOrganization_CreatesOrganizationForNewUser()
    {
        // Arrange
        var command = CreateCommand(createOrganization: true);
        var externalUser = CreateExternalUserInfo();
        var loginResponse = CreateLoginResponse();

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(externalUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(It.IsAny<User>(), command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(loginResponse);

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert
        _personalOrgCreatorMock.Verify(
            p => p.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Once());
    }

    /// <summary>
    /// PR #47 review F2 (D-47-1): a first provider sign-in with createOrganization=true
    /// makes no organization while self-service creation is closed (the shipped
    /// default). The account is still created and signed in.
    /// </summary>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task Handle_WithCreateOrganization_FollowsTheSelfServiceSwitch(bool selfServiceOpen, int organizationsCreated)
    {
        var command = CreateCommand(createOrganization: true);
        var externalUser = CreateExternalUserInfo();
        var organizations = new Mock<IOrganizationRepository>();
        var roles = new Mock<IRoleRepository>();
        roles.Setup(r => r.GetByCodeAsync((Guid?)null, "org-owner", It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateRole(code: "org-owner"));
        organizations.Setup(o => o.CreateAsync(It.IsAny<Organization>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Organization org, CancellationToken _) => org);
        organizations.Setup(o => o.AddMemberAsync(It.IsAny<OrganizationUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((OrganizationUser member, CancellationToken _) => member);
        _providerFactoryMock.Setup(f => f.GetProvider(command.Provider)).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(externalUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(It.IsAny<User>(), command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());
        var settings = selfServiceOpen ? new OrganizationSettings { AllowSelfServiceCreation = true } : new OrganizationSettings();

        var result = await CreateHandlerWithRealOrganizationCreator(settings, organizations.Object, roles.Object)
            .Handle(command, CancellationToken.None);

        result.IsError.Should().BeFalse("the account is created and signed in whatever the switch says");
        organizations.Verify(
            o => o.CreateAsync(It.IsAny<Organization>(), It.IsAny<CancellationToken>()), Times.Exactly(organizationsCreated));
    }

    // --- Provider avatar import -------------------------------------------------
    // The provider's picture URL is never stored on the account: the apps' img-src
    // names this origin only, so a remote URL renders as the initials fallback. What
    // is stored is the key the import returns.

    [Fact]
    public async Task Handle_NewExternalUser_StoresImportedKeyRatherThanTheProviderUrl()
    {
        // Arrange
        var command = CreateCommand();
        var externalUser = CreateExternalUserInfo();

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(externalUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);
        _avatarImporterMock
            .Setup(i => i.TryImportAsync(ProviderPictureUrl, It.IsAny<CancellationToken>()))
            .ReturnsAsync("imported-key.webp");
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(It.IsAny<User>(), command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        _userRepositoryMock.Verify(
            r => r.CreateAsync(
                It.Is<User>(u => u.ProfileImageUrl == "imported-key.webp"),
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_LinkingProviderToExistingAccount_ImportsTheAvatar()
    {
        // Arrange — an account registered by email, only now linked to a provider.
        var command = CreateCommand();
        var existingUser = TestHelpers.CreateUser(email: "external@test.com");
        var externalUser = CreateExternalUserInfo();

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(externalUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingUser);
        _avatarImporterMock
            .Setup(i => i.TryImportAsync(ProviderPictureUrl, It.IsAny<CancellationToken>()))
            .ReturnsAsync("linked-key.webp");
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(existingUser, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        existingUser.ProfileImageUrl.Should().Be("linked-key.webp");
        _userRepositoryMock.Verify(
            r => r.UpdateAsync(existingUser, It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_ReturningUserWithoutAvatar_ImportsTheAvatar()
    {
        // Arrange — an account that signed in before the import existed.
        var command = CreateCommand();
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var externalUser = CreateExternalUserInfo();
        var externalLogin = TestHelpers.CreateUserExternalLogin(userId: userId);

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalLogin);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(externalLogin.UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _avatarImporterMock
            .Setup(i => i.TryImportAsync(ProviderPictureUrl, It.IsAny<CancellationToken>()))
            .ReturnsAsync("backfilled-key.webp");
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        user.ProfileImageUrl.Should().Be("backfilled-key.webp");
    }

    [Fact]
    public async Task Handle_ReturningUserWithAnAvatar_NeverFetchesTheProviderPicture()
    {
        // Arrange — a picture already on the account, whether uploaded by the user or
        // imported on an earlier sign-in. Neither may be silently replaced, and the
        // fetch must not happen at all: that is what keeps this to one call per account.
        var command = CreateCommand();
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        user.SetProfileImage("chosen-by-the-user.webp", userId);
        var externalUser = CreateExternalUserInfo();
        var externalLogin = TestHelpers.CreateUserExternalLogin(userId: userId);

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalLogin);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(externalLogin.UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        user.ProfileImageUrl.Should().Be("chosen-by-the-user.webp");
        _avatarImporterMock.Verify(
            i => i.TryImportAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task Handle_AvatarImportReturnsNothing_SignInStillSucceeds()
    {
        // Arrange — the import failed, was switched off, or the provider sent no
        // picture. None of those is a reason to refuse the sign-in.
        var command = CreateCommand();
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var externalUser = CreateExternalUserInfo();
        var externalLogin = TestHelpers.CreateUserExternalLogin(userId: userId);

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalLogin);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(externalLogin.UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _avatarImporterMock
            .Setup(i => i.TryImportAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(user, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.Token!.AccessToken.Should().Be("access-token");
        user.ProfileImageUrl.Should().BeNull();
        _userRepositoryMock.Verify(
            r => r.UpdateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    #region Silent-linking detective control

    /*
     * A provider that asserts a verified address matching a local account is attached to that
     * account with no consent step and no notification. That is ordinary SSO, but it means
     * control of one Google account can become control of a local one, and the only trace used
     * to be a log line. These tests pin the record that replaced it.
     */

    /// <summary>Arranges a sign-in whose provider identity is new but whose email matches an existing account.</summary>
    private ExternalLoginCommand ArrangeLinkToExistingAccount(
        User existingUser,
        IReadOnlyList<string>? effectivePermissions = null)
    {
        var command = CreateCommand();
        var externalUser = CreateExternalUserInfo(email: existingUser.Email);

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(externalUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingUser);
        _avatarImporterMock
            .Setup(i => i.TryImportAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);
        _permissionRepositoryMock
            .Setup(r => r.GetUserEffectivePermissionsAsync(existingUser.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(effectivePermissions ?? []);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(existingUser, command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        return command;
    }

    [Fact]
    public async Task Handle_LinkingToAnExistingAccount_RecordsTheLink()
    {
        var user = TestHelpers.CreateUser(email: "shared@test.com");
        var command = ArrangeLinkToExistingAccount(user);

        await _handler.Handle(command, CancellationToken.None);

        var linked = _dispatchedEvents.OfType<ExternalProviderLinkedEvent>().Should().ContainSingle().Subject;
        linked.UserId.Should().Be(user.Id);
        linked.Provider.Should().Be("google");
        linked.ProviderUserId.Should().Be("provider-user-123");
        linked.HoldsWildcardPermission.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_LinkingToAnAccountWithTwoFactor_StillRecordsTheLink()
    {
        // THE ONE THAT MATTERS. The link row is written before the two-factor gate, but that
        // gate returns early and the dispatch at the end of a successful sign-in never runs -
        // it drops whatever is pending on the grounds that nobody logged in. Deferring this
        // event to that dispatch would therefore have silenced it for exactly the hardened
        // accounts it exists to report, while the link itself still happened.
        var user = TestHelpers.CreateUser(email: "shared@test.com", twoFactorEnabled: true);
        var command = ArrangeLinkToExistingAccount(user);

        _twoFactorChallengeServiceMock
            .Setup(s => s.CreateChallengeAsync(
                user, command.IpAddress, command.UserAgent, It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IssuedTwoFactorChallenge("challenge-token", null));

        var result = await _handler.Handle(command, CancellationToken.None);

        result.Value.RequiresTwoFactor.Should().BeTrue();
        result.Value.Token.Should().BeNull();
        _dispatchedEvents.OfType<ExternalProviderLinkedEvent>().Should().ContainSingle();
    }

    [Fact]
    public async Task Handle_LinkingToAnAccountThatCanDoAnything_FlagsIt()
    {
        // A wildcard holder is the case worth waking someone for, so the flag has to survive
        // into the audit row rather than being recomputed by whoever reads it later.
        var user = TestHelpers.CreateUser(email: "admin@test.com");
        var command = ArrangeLinkToExistingAccount(user, effectivePermissions: ["users:read", "*"]);

        await _handler.Handle(command, CancellationToken.None);

        _dispatchedEvents.OfType<ExternalProviderLinkedEvent>().Should().ContainSingle()
            .Which.HoldsWildcardPermission.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_LinkingToAnAccountWithAnAreaWildcard_FlagsIt()
    {
        var user = TestHelpers.CreateUser(email: "ops@test.com");
        var command = ArrangeLinkToExistingAccount(user, effectivePermissions: ["users:*"]);

        await _handler.Handle(command, CancellationToken.None);

        _dispatchedEvents.OfType<ExternalProviderLinkedEvent>().Should().ContainSingle()
            .Which.HoldsWildcardPermission.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_BrandNewAccount_RecordsNoLink()
    {
        // Nothing was linked to: the account came into existence with this provider on it, and
        // UserCreatedEvent already says so.
        var command = CreateCommand();
        var externalUser = CreateExternalUserInfo();

        _providerFactoryMock
            .Setup(f => f.GetProvider(command.Provider))
            .Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(externalUser.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(It.IsAny<User>(), command.IpAddress, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        await _handler.Handle(command, CancellationToken.None);

        _dispatchedEvents.OfType<ExternalProviderLinkedEvent>().Should().BeEmpty();
    }

    #endregion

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
        var command = ticked ? CreateCommand() with { StaySignedIn = true } : CreateCommand();
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var externalUser = CreateExternalUserInfo();
        var externalLogin = TestHelpers.CreateUserExternalLogin(userId: userId);
        _providerFactoryMock.Setup(f => f.GetProvider(command.Provider)).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalLogin);
        _userRepositoryMock.Setup(r => r.GetByIdAsync(externalLogin.UserId, It.IsAny<CancellationToken>())).ReturnsAsync(user);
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

    #region OI-326 B1: the sign-in allowance

    private (ExternalLoginCommand Command, User User) ArrangeExistingExternalLogin(
        User? account = null, string providerAddress = "external@test.com")
    {
        var command = CreateCommand();
        var user = account ?? TestHelpers.CreateUser();
        var externalUser = CreateExternalUserInfo(email: providerAddress);
        var externalLogin = TestHelpers.CreateUserExternalLogin(userId: user.Id);
        _providerFactoryMock.Setup(f => f.GetProvider(command.Provider)).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalUser);
        _externalLoginRepositoryMock
            .Setup(r => r.GetByProviderAsync(command.Provider, externalUser.ProviderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(externalLogin);
        _userRepositoryMock.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());
        return (command, user);
    }

    /// <summary>
    /// The provider verified this very address, the proof that confirms an account created from it
    /// (<see cref="User.CreateFromExternalProvider"/>), so an account an administrator created is
    /// confirmed by it too, with its password left alone.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the confirmation dropped.</remarks>
    [Fact]
    public async Task Handle_LinkingToAnUnconfirmedAccount_ConfirmsItsAddress_AndKeepsItsPassword()
    {
        var user = TestHelpers.CreateUser(email: "shared@test.com", emailConfirmed: false);
        user.RequirePasswordChange(Guid.NewGuid());
        var command = ArrangeLinkToExistingAccount(user);

        var result = await _handler.Handle(command, CancellationToken.None);

        result.IsError.Should().BeFalse();
        user.EmailConfirmed.Should().BeTrue();
        user.PasswordHash.Should().Be("TestPasswordHash");
        user.MustChangePassword.Should().BeTrue();
        _userRepositoryMock.Verify(r => r.ConfirmEmailAsync(user.Id, user.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_LinkingToAnUnconfirmedAccountWithTwoFactor_ConfirmsItsAddress_BeforeTheSecondStep()
    {
        var user = TestHelpers.CreateUser(email: "shared@test.com", emailConfirmed: false, twoFactorEnabled: true);
        var command = ArrangeLinkToExistingAccount(user);
        _twoFactorChallengeServiceMock
            .Setup(s => s.CreateChallengeAsync(
                user, command.IpAddress, command.UserAgent, It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IssuedTwoFactorChallenge("challenge-token", null));

        var result = await _handler.Handle(command, CancellationToken.None);

        result.Value.RequiresTwoFactor.Should().BeTrue();
        _userRepositoryMock.Verify(r => r.ConfirmEmailAsync(user.Id, user.Id, It.IsAny<CancellationToken>()), Times.Once,
            "the mailbox was proven whether or not the second step follows");
    }

    /// <summary>
    /// A returning sign-in finds its account by the link, not by the address, and the address at the
    /// provider may have changed since: only the account's own address, written any way, confirms it.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the comparison dropped.</remarks>
    [Theory]
    [InlineData("shared@test.com", true)]
    [InlineData(" Shared@Test.com ", true)]
    [InlineData("moved@test.com", false)]
    [InlineData("shared+other@test.com", false)]
    public async Task Handle_ReturningToAnUnconfirmedAccount_ConfirmsItOnlyWithTheAccountsOwnAddress(
        string providerAddress, bool confirms)
    {
        var (command, user) = ArrangeExistingExternalLogin(
            TestHelpers.CreateUser(email: "shared@test.com", emailConfirmed: false), providerAddress);

        var result = await _handler.Handle(command, CancellationToken.None);

        result.IsError.Should().BeFalse("the link still signs in");
        user.EmailConfirmed.Should().Be(confirms);
        _userRepositoryMock.Verify(r => r.ConfirmEmailAsync(user.Id, user.Id, It.IsAny<CancellationToken>()),
            confirms ? Times.Once() : Times.Never());
    }

    /// <remarks>Deliberate break, verified red: the confirmation moved before the lock is judged.</remarks>
    [Fact]
    public async Task Handle_ASignInTheLockRefuses_ConfirmsNothing()
    {
        var (command, user) = ArrangeExistingExternalLogin(
            TestHelpers.CreateUser(email: "shared@test.com", emailConfirmed: false, status: UserStatus.Locked), "shared@test.com");

        var result = await _handler.Handle(command, CancellationToken.None);

        result.IsError.Should().BeTrue();
        user.EmailConfirmed.Should().BeFalse();
        _userRepositoryMock.Verify(r => r.ConfirmEmailAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_SigningInToAConfirmedAccount_WritesNoConfirmation()
    {
        var (command, _) = ArrangeExistingExternalLogin(TestHelpers.CreateUser(email: "shared@test.com"), "shared@test.com");

        await _handler.Handle(command, CancellationToken.None);

        _userRepositoryMock.Verify(r => r.ConfirmEmailAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_SigningInToTheLinkedAccount_MarksNamingIt()
    {
        var (command, user) = ArrangeExistingExternalLogin();

        var result = await _handler.Handle(command, CancellationToken.None);

        result.IsError.Should().BeFalse();
        _signInAllowance.SecretsAccepted.Should().Be(1);
        _signInAllowance.Proofs.Should().Equal(SignInProof.Account(user.Id));
    }

    [Fact]
    public async Task Handle_TokenThatDoesNotVerify_MarksNothing()
    {
        var command = CreateCommand();
        _providerFactoryMock.Setup(f => f.GetProvider(command.Provider)).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Error.Validation("Token.Invalid", "Invalid token"));

        var result = await _handler.Handle(command, CancellationToken.None);

        result.IsError.Should().BeTrue();
        _signInAllowance.SecretsAccepted.Should().Be(0);
    }

    [Fact]
    public async Task Handle_AnAccountCreatedFromAProvidersToken_MarksNothing_SoItKeepsItsPlace()
    {
        var command = CreateCommand();
        _providerFactoryMock.Setup(f => f.GetProvider(command.Provider)).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateExternalUserInfo());
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        var result = await _handler.Handle(command, CancellationToken.None);

        result.IsError.Should().BeFalse();
        _userRepositoryMock.Verify(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Once());
        _signInAllowance.SecretsAccepted.Should().Be(0, "an account created here keeps its place: one attempt on its network, as before B1");
    }

    [Fact]
    public async Task Handle_LinkingAnAccountThatAlreadyExisted_MarksNamingIt()
    {
        var command = CreateCommand();
        var existing = TestHelpers.CreateUser(email: "external@test.com");
        _providerFactoryMock.Setup(f => f.GetProvider(command.Provider)).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateExternalUserInfo());
        _userRepositoryMock.Setup(r => r.GetByEmailAsync("external@test.com", It.IsAny<CancellationToken>())).ReturnsAsync(existing);
        _loginResponseBuilderMock
            .Setup(b => b.BuildAsync(existing, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .ReturnsAsync(CreateLoginResponse());

        var result = await _handler.Handle(command, CancellationToken.None);

        result.IsError.Should().BeFalse();
        _userRepositoryMock.Verify(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never());
        _signInAllowance.SecretsAccepted.Should().Be(1);
        _signInAllowance.Proofs.Should().Equal(SignInProof.Account(existing.Id));
    }

    #endregion

    /// <summary>
    /// Deviation 470 (b): a refusal after a verified token names no account here, so its success takes
    /// from the window of the person the token named at its provider: never the token, never the address.
    /// </summary>
    [Fact]
    public async Task Handle_AVerifiedTokenWithAnUnverifiedAddress_StillMarksTheSuccess_NamingTheProvidersPerson()
    {
        var command = CreateCommand();
        _providerFactoryMock.Setup(f => f.GetProvider(command.Provider)).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateExternalUserInfo(emailVerified: false));

        (await _handler.Handle(command, CancellationToken.None)).IsError.Should().BeTrue();

        _signInAllowance.SecretsAccepted.Should().Be(1, "the provider's token verified: a refusal after it is no failure");
        _signInAllowance.Proofs.Should().Equal(SignInProof.ProviderIdentity("google", "provider-user-123"));
        _signInAllowance.Proofs.Single().Key.Should().Be("provider:google:provider-user-123")
            .And.NotContain(command.IdToken).And.NotContainEquivalentOf("external@test.com");
    }

    /// <summary>
    /// The providers are looked up whatever the case, so the window is the provider's own name: a
    /// request that spells it otherwise reaches the same window, not a fresh one.
    /// </summary>
    [Fact]
    public async Task Handle_TheProvidersNameSpelledOtherwise_NamesTheSameWindow()
    {
        var command = CreateCommand(provider: "GoOgLe");
        _providerFactoryMock.Setup(f => f.GetProvider("GoOgLe")).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateExternalUserInfo(emailVerified: false));

        (await _handler.Handle(command, CancellationToken.None)).IsError.Should().BeTrue();

        _signInAllowance.Proofs.Should().Equal(SignInProof.ProviderIdentity("google", "provider-user-123"));
    }

    /// <summary>Deviation 470 (b): the never-recycle refusal names the provider's person too.</summary>
    [Fact]
    public async Task Handle_AnAddressReservedForever_MarksTheSuccess_NamingTheProvidersPerson()
    {
        var command = CreateCommand();
        _providerFactoryMock.Setup(f => f.GetProvider(command.Provider)).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateExternalUserInfo());
        _tombstoneRepositoryMock
            .Setup(r => r.ExistsByEmailHashAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await _handler.Handle(command, CancellationToken.None);

        result.FirstError.Code.Should().Be(UserErrors.DuplicateEmail("external@test.com").Code);
        _userRepositoryMock.Verify(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never());
        _signInAllowance.Proofs.Should().Equal(SignInProof.ProviderIdentity("google", "provider-user-123"));
    }

    /// <summary>Deviation 470 (b): a server that creates no accounts from providers names the provider's person.</summary>
    [Fact]
    public async Task Handle_ProvisioningClosed_MarksTheSuccess_NamingTheProvidersPerson()
    {
        var command = CreateCommand();
        _providerFactoryMock.Setup(f => f.GetProvider(command.Provider)).Returns(_providerMock.Object);
        _providerMock
            .Setup(p => p.ValidateTokenAsync(command.IdToken, command.Nonce, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateExternalUserInfo());

        var result = await CreateHandlerRefusingProvisioning().Handle(command, CancellationToken.None);

        result.FirstError.Code.Should().Be(UserErrors.ExternalRegistrationClosed.Code);
        _signInAllowance.Proofs.Should().Equal(SignInProof.ProviderIdentity("google", "provider-user-123"));
    }
}
