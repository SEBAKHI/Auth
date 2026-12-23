using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.ChangePassword;
using Auth.Application.Interfaces;
using Auth.Application.Validators;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Helpers;
using ErrorOr;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.Authentication.Commands;

/// <summary>
/// Unit tests for ChangePasswordCommandHandler.
/// </summary>
public class ChangePasswordCommandHandlerTests
{
    // S20 (PK12): the passkeys the 72-hour revocation sees, on a fixed clock.
    private static readonly DateTimeOffset PasskeyNow = new(2026, 11, 5, 9, 14, 0, TimeSpan.Zero);
    private readonly Mock<Auth.Domain.Interfaces.Repositories.IUserPasskeyRepository> _passkeysMock = PasskeyTestDoubles.EmptyRepository();
    private readonly Mock<MediatR.IPublisher> _passkeyPublisherMock = new();

    private readonly Mock<IUserRepository> _userRepositoryMock;
    private readonly Mock<IPasswordHistoryRepository> _passwordHistoryRepositoryMock;
    private readonly Mock<ICredentialRevocationService> _credentialRevocationMock;
    private readonly Mock<IPasswordHasher> _passwordHasherMock;
    private readonly FakeCredentialHasher _credentialHasher = new();
    private readonly Mock<IDomainEventDispatcher> _eventDispatcherMock;
    private readonly Mock<ILogger<ChangePasswordCommandHandler>> _loggerMock;
    private readonly PasswordSettings _passwordSettings;
    private readonly SessionSettings _sessionSettings;
    private readonly PasswordValidator _passwordValidator;
    private readonly ChangePasswordCommandHandler _handler;
    private readonly UserSession[] _endedByTheChange = [TestHelpers.CreateUserSession()];

    public ChangePasswordCommandHandlerTests()
    {
        _userRepositoryMock = new Mock<IUserRepository>();
        _passwordHistoryRepositoryMock = new Mock<IPasswordHistoryRepository>();
        _credentialRevocationMock = new Mock<ICredentialRevocationService>();
        _passwordHasherMock = new Mock<IPasswordHasher>();
        _eventDispatcherMock = new Mock<IDomainEventDispatcher>();
        _loggerMock = new Mock<ILogger<ChangePasswordCommandHandler>>();

        _passwordSettings = TestHelpers.CreatePasswordSettings();
        _sessionSettings = TestHelpers.CreateSessionSettings();
        _userRepositoryMock.WritesPasswords(_endedByTheChange);

        _passwordValidator = new PasswordValidator(
            TestHelpers.CreateOptions(_passwordSettings));

        _handler = new ChangePasswordCommandHandler(
            _userRepositoryMock.Object,
            _passwordHistoryRepositoryMock.Object,
            _credentialRevocationMock.Object,
            _passwordHasherMock.Object,
            _credentialHasher,
            _passwordValidator,
            TestHelpers.CreatePassingBreachEvaluator(),
            _eventDispatcherMock.Object,
            TestHelpers.CreateAccountLockout(_userRepositoryMock.Object, _passwordSettings),
            TestHelpers.CreateOptions(_passwordSettings),
            TestHelpers.CreateOptions(_sessionSettings),
            PasskeyTestDoubles.Revocation(_passkeysMock, _passkeyPublisherMock.Object, new FixedTimeProvider(PasskeyNow)),
            _loggerMock.Object);
    }

    [Fact]
    public async Task Handle_ValidChange_UpdatesPasswordAndReturnsSuccess()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var command = new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("OldPass1!", user.PasswordHash!))
            .Returns(true);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("NewPass1!", It.IsAny<string>()))
            .Returns(false);

        _passwordHasherMock
            .Setup(h => h.HashPassword("NewPass1!"))
            .Returns("NewHashedPassword");

        _passwordHistoryRepositoryMock
            .Setup(r => r.GetRecentHashesAsync(userId, _passwordSettings.HistoryCount, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<string>());

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        _userRepositoryMock.Verify(r => r.ChangePasswordAsync(
            user, "NewHashedPassword", It.IsAny<SessionEnding?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// OI-114 T9: the password was changed, reset or removed after this act read and verified it. Nothing was
    /// written, so nothing follows: no credential is touched, no passkey goes and nothing is announced.
    /// </summary>
    [Fact]
    public async Task Handle_WhenThePasswordWasReplacedMeanwhile_IsAnInvalidCurrentPassword_AndDoesNothing()
    {
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var hash = user.PasswordHash;
        SetupSuccessfulPasswordChange(userId, user);
        _userRepositoryMock
            .Setup(r => r.ChangePasswordAsync(user, "NewHashedPassword", It.IsAny<SessionEnding?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserErrors.InvalidCurrentPassword);

        var result = await _handler.Handle(
            new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!", TerminateSessions: true), CancellationToken.None);

        result.FirstError.Code.Should().Be(UserErrors.InvalidCurrentPassword.Code);
        user.PasswordHash.Should().Be(hash);
        _credentialRevocationMock.Invocations.Should().BeEmpty();
        _passkeysMock.Verify(r => r.RevokeRegisteredAfterAsync(
            It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
        _userRepositoryMock.Verify(r => r.ClearAutomaticLockAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _eventDispatcherMock.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_UserNotFound_ReturnsNotFoundError()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.NotFound");
    }

    [Fact]
    public async Task Handle_InvalidCurrentPassword_ReturnsInvalidCurrentPasswordError()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var command = new ChangePasswordCommand(userId, "WrongPass1!", "NewPass1!");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("WrongPass1!", user.PasswordHash!))
            .Returns(false);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.InvalidCurrentPassword");
    }

    [Fact]
    public async Task Handle_ExternalOnlyUserWithoutPassword_ReturnsInvalidCurrentPasswordError()
    {
        // Arrange - an external-only account has no password to change; the
        // guard must answer cleanly instead of feeding null to the hasher.
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId, passwordHash: null);
        var command = new ChangePasswordCommand(userId, "Irrelevant1!", "NewPass1!");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.InvalidCurrentPassword");
        _passwordHasherMock.Verify(
            h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WeakNewPassword_ReturnsValidationErrors()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var command = new ChangePasswordCommand(userId, "OldPass1!", "weak");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("OldPass1!", user.PasswordHash!))
            .Returns(true);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.Errors.Should().Contain(e => e.Code.StartsWith("Password."));
    }

    [Fact]
    public async Task Handle_ReusedPasswordFromHistory_ReturnsPasswordRecentlyUsedError()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var command = new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("OldPass1!", user.PasswordHash!))
            .Returns(true);

        _passwordHistoryRepositoryMock
            .Setup(r => r.GetRecentHashesAsync(userId, _passwordSettings.HistoryCount, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<string> { "OldHistoricalHash" });

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("NewPass1!", "OldHistoricalHash"))
            .Returns(true);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.PasswordRecentlyUsed");
    }

    [Fact]
    public async Task Handle_SameAsCurrentPassword_ReturnsPasswordRecentlyUsedError()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var command = new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("OldPass1!", user.PasswordHash!))
            .Returns(true);

        _passwordHistoryRepositoryMock
            .Setup(r => r.GetRecentHashesAsync(userId, _passwordSettings.HistoryCount, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<string>());

        // NewPass1! matches current password hash
        _passwordHasherMock
            .Setup(h => h.VerifyPassword("NewPass1!", user.PasswordHash!))
            .Returns(true);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.PasswordRecentlyUsed");
    }

    [Fact]
    public async Task Handle_ValidChange_CleansUpOldHistory()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var command = new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("OldPass1!", user.PasswordHash!))
            .Returns(true);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("NewPass1!", It.IsAny<string>()))
            .Returns(false);

        _passwordHasherMock
            .Setup(h => h.HashPassword("NewPass1!"))
            .Returns("NewHashedPassword");

        _passwordHistoryRepositoryMock
            .Setup(r => r.GetRecentHashesAsync(userId, _passwordSettings.HistoryCount, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<string>());

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert
        _passwordHistoryRepositoryMock.Verify(r => r.CleanupOldHistoryAsync(
            userId, _passwordSettings.HistoryCount, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_TerminateSessionsTrue_WithCurrentSessionId_RevokesOtherCredentialsAndSparesThisBrowser()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var currentSessionId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var command = new ChangePasswordCommand(
            userId, "OldPass1!", "NewPass1!",
            TerminateSessions: true,
            CurrentSessionId: currentSessionId,
            IdpSessionToken: "sso-cookie");

        SetupSuccessfulPasswordChange(userId, user);

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert — the other sessions and the other browsers end with the password, this one is
        // spared by its fingerprints (never by the plain cookie), and the revocation service takes
        // what the ended sessions hold: their refresh tokens and their access tokens.
        _userRepositoryMock.Verify(r => r.ChangePasswordAsync(
            user, "NewHashedPassword",
            new SessionEnding(currentSessionId, "Password changed", _credentialHasher.CandidatesFor("sso-cookie")),
            CancellationToken.None), Times.Once);
        _credentialRevocationMock.Verify(s => s.RevokeCredentialsAfterEndingAsync(
            userId, _endedByTheChange, currentSessionId, "sso-cookie", userId, "Password changed"), Times.Once);
    }

    [Fact]
    public async Task Handle_TerminateSessionsTrue_WithoutCurrentSessionId_RevokesEverything()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var command = new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!", TerminateSessions: true);

        SetupSuccessfulPasswordChange(userId, user);

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert
        _userRepositoryMock.Verify(r => r.ChangePasswordAsync(
            user, "NewHashedPassword", new SessionEnding(null, "Password changed"), CancellationToken.None), Times.Once);
        _credentialRevocationMock.Verify(s => s.RevokeCredentialsAfterEndingAsync(
            userId, _endedByTheChange, null, null, userId, "Password changed"), Times.Once);
    }

    [Fact]
    public async Task Handle_TerminateSessionsFalse_RevokesNothing()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var command = new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!", TerminateSessions: false);

        SetupSuccessfulPasswordChange(userId, user);

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert
        _userRepositoryMock.Verify(r => r.ChangePasswordAsync(
            user, "NewHashedPassword", null, It.IsAny<CancellationToken>()), Times.Once);
        _credentialRevocationMock.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ValidChange_DispatchesDomainEvents()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        var command = new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!");

        SetupSuccessfulPasswordChange(userId, user);

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert
        _eventDispatcherMock.Verify(d => d.DispatchEventsAsync(
            user, It.IsAny<CancellationToken>()), Times.Once);
    }

    private void SetupSuccessfulPasswordChange(Guid userId, User user)
    {
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("OldPass1!", user.PasswordHash!))
            .Returns(true);

        _passwordHasherMock
            .Setup(h => h.VerifyPassword("NewPass1!", It.IsAny<string>()))
            .Returns(false);

        _passwordHasherMock
            .Setup(h => h.HashPassword("NewPass1!"))
            .Returns("NewHashedPassword");

        _passwordHistoryRepositoryMock
            .Setup(r => r.GetRecentHashesAsync(userId, _passwordSettings.HistoryCount, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<string>());
    }

    /// <summary>
    /// S20 (PK12, ARR-0667): a password change revokes the passkeys registered in the 72 hours
    /// before it, with its reason, and the notice lists those that stay with their dates.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the revocation dropped from this path.</remarks>
    [Fact]
    public async Task Handle_ValidChange_RevokesThePasskeysOfTheLast72Hours_AndListsTheOthers()
    {
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        _userRepositoryMock.Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _passwordHasherMock.Setup(h => h.VerifyPassword("OldPass1!", user.PasswordHash!)).Returns(true);
        _passwordHasherMock.Setup(h => h.VerifyPassword("NewPass1!", It.IsAny<string>())).Returns(false);
        _passwordHasherMock.Setup(h => h.HashPassword("NewPass1!")).Returns("NewHashedPassword");
        _passwordHistoryRepositoryMock
            .Setup(r => r.GetRecentHashesAsync(userId, _passwordSettings.HistoryCount, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<string>());
        var cutoff = PasskeyNow.UtcDateTime.AddHours(-72);
        var recent = PasskeyTestDoubles.Live(userId, PasskeyNow.UtcDateTime.AddHours(-71), "Recent");
        var older = PasskeyTestDoubles.Live(userId, PasskeyNow.UtcDateTime.AddHours(-73), "Older");
        PasskeyTestDoubles.AsTable(_passkeysMock, revocationFails: false, recent, older);

        var result = await _handler.Handle(new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _passkeysMock.Verify(r => r.RevokeRegisteredAfterAsync(
            userId, cutoff, Auth.Domain.Constants.PasskeyRemovalReasons.PasswordChange, userId, CancellationToken.None), Times.Once,
            "a passkey registered in the 72 hours before is revoked; the statement keeps the older ones (CreatedAt > @RegisteredAfter)");
        _passkeyPublisherMock.Verify(p => p.Publish(
            It.Is<Auth.Domain.Events.PasskeyRemovedEvent>(e => e.PasskeyId == recent.Id
                && e.Reason == Auth.Domain.Constants.PasskeyRemovalReasons.PasswordChange && e.RemovedBy == userId
                && e.Name == "Recent" && e.AddedAtUtc == recent.CreatedAt),
            CancellationToken.None), Times.Once);
        user.DomainEvents.OfType<Auth.Domain.Events.PasswordChangedEvent>().Single().Passkeys
            .Should().Equal(new Auth.Domain.Events.PasskeySummary("Older", older.CreatedAt, older.LastUsedAt));
    }

    /// <summary>
    /// REVIEW 150 F2: a revocation that fails never fails the change, is logged once at Error,
    /// and the notice's list, read after it, shows the recent passkey too: the one the owner
    /// most needs to see is never the one it hides.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the list read before the revocation again.</remarks>
    [Fact]
    public async Task Handle_ValidChange_WhenTheRevocationFails_TheNoticeListsTheRecentPasskeyToo()
    {
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        SetupSuccessfulPasswordChange(userId, user);
        var recent = PasskeyTestDoubles.Live(userId, PasskeyNow.UtcDateTime.AddHours(-71), "Recent");
        var older = PasskeyTestDoubles.Live(userId, PasskeyNow.UtcDateTime.AddHours(-73), "Older");
        PasskeyTestDoubles.AsTable(_passkeysMock, revocationFails: true, recent, older);
        var log = new CapturingLogger<Auth.Application.Features.Passkeys.Common.RecentPasskeyRevocation>();

        var result = await Handler(log).Handle(new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!"), CancellationToken.None);

        result.IsError.Should().BeFalse("the password is already changed");
        log.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Error)
            .Which.Message.Should().StartWith(Auth.Domain.Constants.PasskeySignalCodes.RevocationFailed);
        user.DomainEvents.OfType<Auth.Domain.Events.PasswordChangedEvent>().Single().Passkeys.Select(passkey => passkey.Name)
            .Should().BeEquivalentTo(["Recent", "Older"], "a passkey the revocation left live still signs in, so the notice lists it");
    }

    /// <summary>
    /// REVIEW 150 F1, F2 and REVIEW-FIXES 150 F14: from the write on, a client that disconnects
    /// cannot skip any step. The sessions, the passkeys and their list, the lock, the history and
    /// the event all run with no request token, so the owner is still told.
    /// </summary>
    /// <remarks>
    /// Deliberate breaks, each verified red: the request's token back on the dispatch; the
    /// revocation moved back to the end.
    /// </remarks>
    [Fact]
    public async Task Handle_ACallerThatDisconnectsAfterTheWrite_CannotSkipAnyStep()
    {
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        SetupSuccessfulPasswordChange(userId, user);
        using var request = new CancellationTokenSource();
        _userRepositoryMock
            .Setup(r => r.ChangePasswordAsync(user, "NewHashedPassword", It.IsAny<SessionEnding?>(), CancellationToken.None))
            .Callback(request.Cancel)
            .ReturnsAsync(PasswordWriteDoubles.Ended(_endedByTheChange));
        // Every later step that takes a token stops on a cancelled one, as a database call does.
        _credentialRevocationMock
            .Setup(s => s.RevokeCredentialsAsync(userId, It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, Guid? _, string? _, Guid? _, string _, CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(1);
            });
        _passwordHistoryRepositoryMock
            .Setup(r => r.CleanupOldHistoryAsync(userId, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, int _, CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            });
        _eventDispatcherMock
            .Setup(d => d.DispatchEventsAsync(It.IsAny<Auth.Domain.Primitives.AggregateRoot>(), It.IsAny<CancellationToken>()))
            .Returns((Auth.Domain.Primitives.AggregateRoot _, CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            });
        var recent = PasskeyTestDoubles.Live(userId, PasskeyNow.UtcDateTime.AddHours(-71), "Recent");
        PasskeyTestDoubles.AsTable(_passkeysMock, revocationFails: false, recent);

        var result = await _handler.Handle(
            new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!", TerminateSessions: true), request.Token);

        result.IsError.Should().BeFalse("the password is written: the rest runs whatever the client does");
        _credentialRevocationMock.Verify(s => s.RevokeCredentialsAfterEndingAsync(
            userId, _endedByTheChange, null, null, userId, "Password changed"), Times.Once,
            "what the ended sessions hold goes whatever the client does");
        _credentialRevocationMock.Verify(s => s.RevokeCredentialsAsync(
            userId, It.IsAny<Guid?>(), It.IsAny<string?>(), userId, "Password changed", CancellationToken.None), Times.Once,
            "and once more after the recent passkey went (REVIEW 151 F2)");
        _passkeysMock.Verify(r => r.RevokeRegisteredAfterAsync(
            userId, It.IsAny<DateTime>(), Auth.Domain.Constants.PasskeyRemovalReasons.PasswordChange, userId, CancellationToken.None), Times.Once,
            "the recent passkeys go whatever the client does");
        _passkeysMock.Verify(r => r.GetLiveAsync(userId, PasskeyTestDoubles.RpId, CancellationToken.None), Times.Once);
        _userRepositoryMock.Verify(r => r.ClearAutomaticLockAsync(userId, CancellationToken.None), Times.Once);
        _passwordHistoryRepositoryMock.Verify(r => r.CleanupOldHistoryAsync(userId, It.IsAny<int>(), CancellationToken.None), Times.Once);
        _eventDispatcherMock.Verify(d => d.DispatchEventsAsync(user, CancellationToken.None), Times.Once, "the owner is still told");
    }

    /// <summary>
    /// OI-114 T13: the password and the end of the other sessions are saved, so no step after them turns the answer into
    /// a failure. The steps after the one that failed still run, the change is recorded and told once, and an operator
    /// reads one line at Error with the person's id.
    /// </summary>
    /// <remarks>
    /// Deliberate breaks, each verified red: a step after the write let through uncaught; the event left out when a step
    /// before it failed.
    /// </remarks>
    [Theory]
    [InlineData("tokens")]
    [InlineData("passkeys")]
    [InlineData("their sessions")]
    [InlineData("list")]
    [InlineData("lock")]
    [InlineData("history")]
    [InlineData("event")]
    public async Task Handle_AStepThatFailsAfterTheWrite_DoesNotFailTheChange(string failing)
    {
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        SetupSuccessfulPasswordChange(userId, user);
        var ran = new List<string>();
        void Step(string name)
        {
            ran.Add(name);
            if (name == failing)
            {
                throw new OperationCanceledException("a command that ran out of time");
            }
        }

        _credentialRevocationMock
            .Setup(s => s.RevokeCredentialsAfterEndingAsync(userId, It.IsAny<IReadOnlyList<UserSession>>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string>()))
            .Callback(() => Step("tokens")).ReturnsAsync(1);
        _passkeysMock
            .Setup(r => r.RevokeRegisteredAfterAsync(userId, It.IsAny<DateTime>(), It.IsAny<string>(), userId, It.IsAny<CancellationToken>()))
            .Callback(() => Step("passkeys")).ReturnsAsync([PasskeyTestDoubles.Live(userId, PasskeyNow.UtcDateTime.AddHours(-71), "Recent")]);
        _credentialRevocationMock
            .Setup(s => s.RevokeCredentialsAsync(userId, It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => Step("their sessions")).ReturnsAsync(1);
        _passkeysMock
            .Setup(r => r.GetLiveAsync(userId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => Step("list")).ReturnsAsync([]);
        _userRepositoryMock
            .Setup(r => r.ClearAutomaticLockAsync(userId, It.IsAny<CancellationToken>()))
            .Callback(() => Step("lock"));
        _passwordHistoryRepositoryMock
            .Setup(r => r.CleanupOldHistoryAsync(userId, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback(() => Step("history")).Returns(Task.CompletedTask);
        _eventDispatcherMock
            .Setup(d => d.DispatchEventsAsync(user, It.IsAny<CancellationToken>()))
            .Callback(() => Step("event")).Returns(Task.CompletedTask);
        var log = new CapturingLogger<ChangePasswordCommandHandler>();

        var result = await Handler(own: log).Handle(
            new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!", TerminateSessions: true), CancellationToken.None);

        result.IsError.Should().BeFalse("the password is already changed");
        string[] steps = ["tokens", "passkeys", "their sessions", "list", "lock", "history", "event"];
        ran.Should().Equal(steps.Where(step => failing != "passkeys" || step != "their sessions"),
            "each step runs once, whichever failed; with no passkey revoked there is no sign-in of it to end");
        user.DomainEvents.OfType<Auth.Domain.Events.PasswordChangedEvent>().Should().ContainSingle();
        log.Entries.Where(entry => entry.Level == LogLevel.Error).Should().ContainSingle()
            .Which.Values.Should().Contain(userId.ToString());
    }

    private ChangePasswordCommandHandler Handler(
        Microsoft.Extensions.Logging.ILogger<Auth.Application.Features.Passkeys.Common.RecentPasskeyRevocation>? log = null,
        Microsoft.Extensions.Logging.ILogger<ChangePasswordCommandHandler>? own = null) =>
        new(
            _userRepositoryMock.Object,
            _passwordHistoryRepositoryMock.Object,
            _credentialRevocationMock.Object,
            _passwordHasherMock.Object,
            _credentialHasher,
            _passwordValidator,
            TestHelpers.CreatePassingBreachEvaluator(),
            _eventDispatcherMock.Object,
            TestHelpers.CreateAccountLockout(_userRepositoryMock.Object, _passwordSettings),
            TestHelpers.CreateOptions(_passwordSettings),
            TestHelpers.CreateOptions(_sessionSettings),
            PasskeyTestDoubles.Revocation(_passkeysMock, _passkeyPublisherMock.Object, new FixedTimeProvider(PasskeyNow), log),
            own ?? _loggerMock.Object);

    /// <summary>
    /// REVIEW 151 F2: a change that revoked a recent passkey ends the other sessions once more after
    /// it, so a passkey sign-in in flight whose session was written after the first sweep is ended.
    /// With the sessions kept by configuration nothing is swept, before or after.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the second sweep dropped.</remarks>
    [Theory]
    [InlineData(true, new[] { "sessions", "passkeys", "sessions once more" })]
    [InlineData(false, new[] { "passkeys" })]
    public async Task Handle_AChangeThatRevokesARecentPasskey_EndsTheOtherSessionsOnceMoreAfterIt(bool terminateSessions, string[] expected)
    {
        var userId = Guid.NewGuid();
        var user = TestHelpers.CreateUser(id: userId);
        SetupSuccessfulPasswordChange(userId, user);
        var calls = new List<string>();
        _credentialRevocationMock
            .Setup(s => s.RevokeCredentialsAfterEndingAsync(userId, It.IsAny<IReadOnlyList<UserSession>>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string>()))
            .Callback(() => calls.Add("sessions"))
            .ReturnsAsync(1);
        _credentialRevocationMock
            .Setup(s => s.RevokeCredentialsAsync(userId, It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("sessions once more"))
            .ReturnsAsync(1);
        var recent = PasskeyTestDoubles.Live(userId, PasskeyNow.UtcDateTime.AddHours(-71), "Recent");
        _passkeysMock
            .Setup(r => r.RevokeRegisteredAfterAsync(userId, It.IsAny<DateTime>(), Auth.Domain.Constants.PasskeyRemovalReasons.PasswordChange, userId, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("passkeys"))
            .ReturnsAsync([recent]);

        var result = await _handler.Handle(
            new ChangePasswordCommand(userId, "OldPass1!", "NewPass1!", TerminateSessions: terminateSessions), CancellationToken.None);

        result.IsError.Should().BeFalse();
        calls.Should().Equal(expected);
    }
}
