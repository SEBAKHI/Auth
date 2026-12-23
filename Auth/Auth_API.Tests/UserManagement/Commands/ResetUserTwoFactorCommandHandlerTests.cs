using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Users.ResetUserTwoFactor;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Primitives;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.UserManagement.Commands;

/// <summary>
/// S08 T9: an administrator's reset of another account's second factor. First
/// the administrator's own session — recent and two factors, by the real
/// reauthentication guard (D-57-1) — before the account is read at all. Never
/// one's own or the system account's — refused before the target's grants are
/// read; never an account whose platform authority the actor's does not cover
/// (no amplification, by the rule every grant obeys); then every credential of
/// the account revoked, then the row and the flag in one store call (row 102
/// (b): a failure leaves the account signed out with its factor, and a retry
/// completes), and the event — naming the actor — after the commit.
/// </summary>
public class ResetUserTwoFactorCommandHandlerTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Target = Guid.NewGuid();
    private static readonly Guid ActorSession = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 10, 9, 12, 0, 0, DateTimeKind.Utc);

    private readonly Mock<IUserSessionRepository> _sessions = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IPermissionRepository> _permissions = new();
    private readonly Mock<ITwoFactorStateStore> _store = new();
    private readonly Mock<ICredentialRevocationService> _revocation = new();
    private readonly Mock<IDomainEventDispatcher> _dispatcher = new();
    private readonly List<IDomainEvent> _dispatched = [];
    private readonly List<string> _calls = [];
    private readonly PasswordSettings _passwordSettings = TestHelpers.CreatePasswordSettings();

    public ResetUserTwoFactorCommandHandlerTests()
    {
        GivenActorSession(AuthenticationMethods.Password.With(AuthenticationMethods.Totp));
        _dispatcher
            .Setup(d => d.DispatchEventsAsync(It.IsAny<AggregateRoot>(), It.IsAny<CancellationToken>()))
            .Callback<AggregateRoot, CancellationToken>((root, _) =>
            {
                _calls.Add("dispatch");
                _dispatched.AddRange(root.DomainEvents);
            })
            .Returns(Task.CompletedTask);
        _store.Setup(s => s.TryResetAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => _calls.Add("reset"))
            .ReturnsAsync(new TwoFactorResetResult([]));
        _revocation
            .Setup(r => r.RevokeAllCredentialsAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => _calls.Add("revoke"))
            .ReturnsAsync(2);
    }

    private ResetUserTwoFactorCommandHandler Handler() =>
        new(
            new ReauthenticationGuard(
                _sessions.Object,
                TestHelpers.CreateOptions(new TwoFactorSettings()),
                TestHelpers.AccessToken(Now),
                new FixedTimeProvider(new DateTimeOffset(Now)),
                Mock.Of<ILogger<ReauthenticationGuard>>()),
            _users.Object,
            _permissions.Object,
            Held.GrantGuard(_permissions),
            TestHelpers.CreatePasswordOrAppGuard(_store.Object, _permissions.Object),
            _store.Object,
            _revocation.Object,
            _dispatcher.Object,
            TestHelpers.CreateSecondFactorLockout(_passwordSettings),
            _publisher.Object,
            _bindCodes.Object,
            new FixedTimeProvider(new DateTimeOffset(Now)),
            Mock.Of<ILogger<ResetUserTwoFactorCommandHandler>>());

    private readonly Mock<MediatR.IPublisher> _publisher = new();
    private readonly Mock<ITwoFactorBindCodeRepository> _bindCodes = new();

    private static ResetUserTwoFactorCommand Command(Guid target, Guid actor) => new(target, actor, ActorSession);

    private void GivenActorSession(AuthenticationMethods methods, int signedInMinutesAgo = 2) =>
        _sessions.Setup(r => r.GetByIdAsync(ActorSession, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUserSession(
                id: ActorSession, userId: Actor, createdAt: Now.AddMinutes(-signedInMinutesAgo), methods: methods));

    private void GivenTarget(Guid id, bool flag = true, bool factorRow = true, params string[] platformPermissions)
    {
        _users.Setup(r => r.GetByIdAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUser(id: id, email: "target@example.org", twoFactorEnabled: flag));
        _permissions.Setup(r => r.GetUserEffectivePermissionsAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(platformPermissions);
        _store.Setup(s => s.GetSnapshotAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(factorRow
                ? new TwoFactorSnapshot(id, "v2:secret", "[]", isEnabled: true, failedAttempts: 5, lockedUntil: DateTime.UtcNow.AddMinutes(10))
                : null);
    }

    private void GivenActorHolds(params string[] permissions) =>
        _permissions.Setup(r => r.GetUserEffectivePermissionsAsync(Actor, It.IsAny<CancellationToken>()))
            .ReturnsAsync(permissions);

    private void VerifyNothingChanged()
    {
        _store.Verify(s => s.TryResetAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _revocation.Verify(r => r.RevokeAllCredentialsAsync(
            It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _dispatched.Should().BeEmpty();
    }

    // ── D-57-1: the administrator's own session, before the account is read ──

    [Fact]
    public async Task ActorSessionThatProvedOnlyThePassword_IsRefused_BeforeTheAccountIsRead()
    {
        // S08's own threat: a stolen administrator password, no second factor, the
        // switch off. It must not strip anyone's factor.
        GivenActorSession(AuthenticationMethods.Password);
        GivenTarget(Target);
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);
        VerifyTheAccountWasNeverRead();
    }

    [Fact]
    public async Task ActorTwoFactorSessionTooOld_IsRefused_BeforeTheAccountIsRead()
    {
        GivenActorSession(AuthenticationMethods.Password.With(AuthenticationMethods.Totp), signedInMinutesAgo: 16);
        GivenTarget(Target);
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);
        VerifyTheAccountWasNeverRead();
    }

    private void VerifyTheAccountWasNeverRead()
    {
        _users.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _permissions.Verify(r => r.GetUserEffectivePermissionsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _store.Verify(s => s.GetSnapshotAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyNothingChanged();
    }

    [Fact]
    public async Task OwnAccount_IsRefused_BeforeAnyGrantIsRead()
    {
        GivenTarget(Actor, platformPermissions: "users:*");
        GivenActorHolds("*");

        var result = await Handler().Handle(Command(Actor, Actor), CancellationToken.None);

        result.FirstError.Code.Should().Be(TwoFactorErrors.ResetNotPermitted.Code);
        _permissions.Verify(r => r.GetUserEffectivePermissionsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyNothingChanged();
    }

    [Fact]
    public async Task SystemAccount_IsRefused_BeforeAnyGrantIsRead()
    {
        GivenTarget(WellKnownUserIds.System);
        GivenActorHolds("*");

        var result = await Handler().Handle(Command(WellKnownUserIds.System, Actor), CancellationToken.None);

        result.FirstError.Code.Should().Be(TwoFactorErrors.ResetNotPermitted.Code);
        _permissions.Verify(r => r.GetUserEffectivePermissionsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyNothingChanged();
    }

    [Fact]
    public async Task TargetWithMoreAuthority_IsRefused_NoAmplification()
    {
        // A user-manager (users:*) may not reset a super-admin (*): whoever set the
        // next factor up would hold "*".
        GivenTarget(Target, platformPermissions: "*");
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.FirstError.Code.Should().Be(TwoFactorErrors.ResetNotPermitted.Code);
        result.FirstError.Type.Should().Be(ErrorOr.ErrorType.Forbidden);
        _permissions.Verify(r => r.GetUserEffectivePermissionsAsync(Actor, It.IsAny<CancellationToken>()), Times.Once,
            "the actor's own permissions are read live, never taken from the token");
        VerifyNothingChanged();
    }

    [Fact]
    public async Task NothingToReset_IsRefused()
    {
        GivenTarget(Target, flag: false, factorRow: false);
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.FirstError.Code.Should().Be(UserErrors.TwoFactorNotEnabled.Code);
        VerifyNothingChanged();
    }

    /// <summary>
    /// OI-341: the app is all that keeps an administrator who has no password from their mailbox, so it
    /// goes only once they have one. Whoever holds nothing on the platform is reset as before.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the condition dropped.</remarks>
    [Theory]
    [InlineData("users:read", true)]
    [InlineData(null, false)]
    public async Task ATargetWithoutAPassword_IsReset_OnlyWhileItHoldsNothingOnThePlatform(string? holds, bool refused)
    {
        GivenTarget(Target, platformPermissions: holds is null ? [] : [holds]);
        _users.Setup(r => r.GetByIdAsync(Target, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUser(id: Target, email: "target@example.org", twoFactorEnabled: true, passwordHash: null));
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        if (refused)
        {
            result.FirstError.Should().Be(TwoFactorErrors.ResetNeedsPassword);
            VerifyNothingChanged();
        }
        else
        {
            result.IsError.Should().BeFalse();
            _store.Verify(s => s.TryResetAsync(Target, Actor, It.IsAny<CancellationToken>()), Times.Once);
        }
    }

    [Fact]
    public async Task ARowWithoutTheFlag_IsReset()
    {
        // The two sources of truth disagree: the reset repairs them both.
        GivenTarget(Target, flag: false, factorRow: true);
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _store.Verify(s => s.TryResetAsync(Target, Actor, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Reset_RevokesEveryCredential_ThenRemovesTheFactor_ThenTellsTheOwner_NamingTheActor()
    {
        GivenTarget(Target, platformPermissions: "users:read");
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.IsError.Should().BeFalse();
        // Row 102 (b): never a factor removed while the sessions it protected live on.
        _calls.Should().Equal("revoke", "reset", "dispatch");
        _revocation.Verify(r => r.RevokeAllCredentialsAsync(
            Target, Actor, "Two-factor authentication reset by an administrator", CancellationToken.None), Times.Once);
        _dispatched.Should().ContainSingle().Which.Should().BeOfType<TwoFactorResetEvent>()
            .Which.Should().Match<TwoFactorResetEvent>(e => e.UserId == Target && e.ResetBy == Actor);
    }

    [Fact]
    public async Task AFailedReset_LeavesTheAccountSignedOutWithItsFactor_AndARetryCompletes()
    {
        GivenTarget(Target);
        GivenActorHolds("users:*");
        _store.SetupSequence(s => s.TryResetAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the database went away"))
            .ReturnsAsync(new TwoFactorResetResult([]));

        var first = async () => await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        await first.Should().ThrowAsync<InvalidOperationException>();
        _revocation.Verify(r => r.RevokeAllCredentialsAsync(
            Target, Actor, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once,
            "the account is signed out before the factor goes");
        _dispatched.Should().BeEmpty("nothing was reset, so nothing is audited or mailed");

        // The factor row is still there, so the same request, sent again, completes.
        var retry = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        retry.IsError.Should().BeFalse();
        _revocation.Verify(r => r.RevokeAllCredentialsAsync(
            Target, Actor, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _dispatched.Should().ContainSingle().Which.Should().BeOfType<TwoFactorResetEvent>();
    }

    [Fact]
    public async Task AnApplicationUser_WithNoPlatformPermission_CanBeResetByAUserManager()
    {
        GivenTarget(Target);
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.IsError.Should().BeFalse();
    }

    // ── X12 PR B, LK4 (4): a hard-locked factor only after the owner's reset ──
    //
    // Whoever drove a second factor to the consecutive-failure limit knew the
    // password, so resetting the factor first would hand them the account. The
    // gate sits after the account's own checks and before anything is revoked.
    // Deliberate break: remove the predicate (EnsureAdministratorMayReset always
    // succeeds) — the three refusal cases turn red.

    private static readonly DateTime LockedAt = new(2026, 10, 12, 9, 0, 0, DateTimeKind.Utc);

    private void GivenHardLockedTarget(DateTime? passwordChangedAt, int failedAttempts = 100)
    {
        _users.Setup(r => r.GetByIdAsync(Target, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUser(
                id: Target, email: "target@example.org", twoFactorEnabled: true,
                passwordChangedAt: passwordChangedAt, passwordEverChanged: passwordChangedAt is not null));
        _permissions.Setup(r => r.GetUserEffectivePermissionsAsync(Target, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<string>());
        _store.Setup(s => s.GetSnapshotAsync(Target, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwoFactorSnapshot(
                Target, "v2:secret", "[]", isEnabled: true, failedAttempts: failedAttempts,
                lockedUntil: LockedAt.AddMinutes(15), modifiedAt: LockedAt));
    }

    [Fact]
    public async Task HardLockedFactor_WithNoPasswordResetSince_IsRefused_AndNothingIsRevoked()
    {
        GivenHardLockedTarget(passwordChangedAt: LockedAt.AddDays(-3));
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.FirstError.Code.Should().Be(TwoFactorErrors.PasswordResetRequiredFirst.Code);
        result.FirstError.Code.Should().Be("TwoFactor.PasswordResetRequiredFirst");
        result.FirstError.Type.Should().Be(ErrorOr.ErrorType.Forbidden);
        VerifyNothingChanged();
    }

    /// <summary>
    /// REVIEW 151 F2: write, then read, on both sides. A passkey sign-in in flight records its
    /// assertion while the passkey is live, writes its session, then reads the passkey again; a
    /// reset that revoked passkeys ends the sessions once more after them, so whichever write
    /// lands second sees the other's.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the second sweep dropped.</remarks>
    [Fact]
    public async Task AResetThatRevokesPasskeys_EndsTheSessionsOnceMoreAfterThem()
    {
        GivenTarget(Target);
        GivenActorHolds("users:*");
        _store.Setup(s => s.TryResetAsync(Target, Actor, It.IsAny<CancellationToken>()))
            .Callback(() => _calls.Add("reset"))
            .ReturnsAsync(new TwoFactorResetResult([PasskeyTestDoubles.Live(Target, Now.AddDays(-30))]));

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _calls.Should().Equal(["revoke", "reset", "revoke", "dispatch"],
            "the sessions first, then the factor and the passkeys, then the sessions again");
    }

    [Fact]
    public async Task HardLockedFactor_PasswordResetAfterTheLock_Proceeds()
    {
        GivenHardLockedTarget(passwordChangedAt: LockedAt.AddMinutes(30));
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _calls.Should().Equal(["revoke", "reset", "dispatch"], "S08's order, unchanged once the gate is passed");
    }

    [Theory]
    [InlineData(-1)] // a second before the lock
    [InlineData(0)]  // the same instant is not later
    public async Task HardLockedFactor_PasswordResetNotAfterTheLock_IsRefused(int secondsAfterTheLock)
    {
        GivenHardLockedTarget(passwordChangedAt: LockedAt.AddSeconds(secondsAfterTheLock));
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.FirstError.Code.Should().Be(TwoFactorErrors.PasswordResetRequiredFirst.Code);
        VerifyNothingChanged();
    }

    [Fact]
    public async Task HardLockedFactor_OnAnAccountThatNeverChangedItsPassword_IsRefused()
    {
        GivenHardLockedTarget(passwordChangedAt: null);
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.FirstError.Code.Should().Be(TwoFactorErrors.PasswordResetRequiredFirst.Code);
        VerifyNothingChanged();
    }

    [Fact]
    public async Task FactorBelowTheLimit_IsResetAsInS08_WhateverThePasswordStamp()
    {
        GivenHardLockedTarget(passwordChangedAt: LockedAt.AddDays(-3), failedAttempts: 99);
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.IsError.Should().BeFalse("the gate is for the hard lock alone");
        _calls.Should().Equal(["revoke", "reset", "dispatch"]);
    }

    [Fact]
    public async Task UnderLegacy_ThereIsNoLimit_SoNoGate()
    {
        _passwordSettings.ConsecutiveFailureMode = ConsecutiveFailureMode.Legacy;
        GivenHardLockedTarget(passwordChangedAt: LockedAt.AddDays(-3), failedAttempts: 250);
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.IsError.Should().BeFalse("Legacy caps nothing, so there is no hard lock to gate");
    }

    [Fact]
    public async Task TheGate_ComesAfterTheAccountsOwnChecks()
    {
        // No amplification still answers first: an administrator who could not reset
        // this account at all learns nothing about its factor.
        GivenHardLockedTarget(passwordChangedAt: null);
        _permissions.Setup(r => r.GetUserEffectivePermissionsAsync(Target, It.IsAny<CancellationToken>()))
            .ReturnsAsync(["roles:*"]);
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.FirstError.Code.Should().Be(TwoFactorErrors.ResetNotPermitted.Code);
    }

    // ── S20 (M8(4), PK12): a passkey is a factor the reset removes ──

    /// <summary>
    /// An account whose only factor is a passkey — no TwoFactorAuth row, the flag 0 — is reset:
    /// the store revokes its passkeys in the reset's own transaction, and one removal event per
    /// passkey writes its audit row. The owner is told by the reset's own notice
    /// (<c>TwoFactorResetEvent</c>), not once per passkey (REVIEW 150 F12).
    /// </summary>
    /// <remarks>Deliberate break, verified red: the passkey clause dropped from the precondition.</remarks>
    [Fact]
    public async Task PasskeyOnlyAccount_IsReset_AndEachRevokedPasskeyIsPublished()
    {
        GivenTarget(Target, flag: false, factorRow: false);
        GivenActorHolds("users:*");
        _store.Setup(s => s.GetQualifyingFactorsAsync(Target, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QualifyingSecondFactors(Totp: false, Passkey: true));
        Auth.Domain.Entities.UserPasskey[] revoked =
        [
            PasskeyTestDoubles.Live(Target, Now.AddDays(-9), "Phone"),
            PasskeyTestDoubles.Live(Target, Now.AddDays(-2), "Laptop"),
        ];
        _store.Setup(s => s.TryResetAsync(Target, Actor, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwoFactorResetResult(revoked));

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _store.Verify(s => s.TryResetAsync(Target, Actor, CancellationToken.None), Times.Once);
        foreach (var passkey in revoked)
        {
            _publisher.Verify(p => p.Publish(
                It.Is<PasskeyRemovedEvent>(e => e.UserId == Target && e.PasskeyId == passkey.Id && e.Name == passkey.Name
                    && e.Reason == PasskeyRemovalReasons.PeerReset && e.RemovedBy == Actor),
                CancellationToken.None), Times.Once);
        }
    }

    /// <summary>
    /// REVIEW-FIXES 150 F16: the reset's own notice says the passkeys went too, so its event
    /// carries how many the store revoked with the factor; none of them gets a notice of its own.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the event raised with no count (0).</remarks>
    [Fact]
    public async Task Reset_TellsTheOwnerHowManyPasskeysWentWithTheFactor()
    {
        GivenTarget(Target, flag: true, factorRow: true);
        GivenActorHolds("users:*");
        Auth.Domain.Entities.UserPasskey[] revoked =
        [
            PasskeyTestDoubles.Live(Target, Now.AddDays(-9), "Phone"),
            PasskeyTestDoubles.Live(Target, Now.AddDays(-2), "Laptop"),
        ];
        _store.Setup(s => s.TryResetAsync(Target, Actor, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwoFactorResetResult(revoked));

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _dispatched.Should().ContainSingle().Which.Should().BeOfType<TwoFactorResetEvent>()
            .Which.PasskeysRemoved.Should().Be(2, "the owner's notice says the two passkeys went too");
    }

    /// <summary>
    /// REVIEW-FIXES 150 F18 (g): the reset leaves the password as it was, so it ends the account's
    /// outstanding codes to bind a factor: one asked for before the reset binds nothing after it.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the call removed.</remarks>
    [Fact]
    public async Task Reset_EndsTheOutstandingCodesToBindAFactor()
    {
        GivenTarget(Target, flag: true, factorRow: true);
        GivenActorHolds("users:*");

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _bindCodes.Verify(r => r.InvalidateOutstandingForUserAsync(Target, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task AccountWithNoFactorAtAll_IsStillNotEnabled_AndNothingChanges()
    {
        GivenTarget(Target, flag: false, factorRow: false);
        GivenActorHolds("users:*");
        _store.Setup(s => s.GetQualifyingFactorsAsync(Target, It.IsAny<CancellationToken>()))
            .ReturnsAsync(QualifyingSecondFactors.None);

        var result = await Handler().Handle(Command(Target, Actor), CancellationToken.None);

        result.FirstError.Code.Should().Be(UserErrors.TwoFactorNotEnabled.Code);
        VerifyNothingChanged();
        _publisher.Verify(p => p.Publish(It.IsAny<PasskeyRemovedEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
