using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// The second-factor state: the user's two-factor row, the challenge a sign-in
/// consumes, the emailed code a first bind consumes, and the account flag the
/// sign-in gate reads. Every change is one
/// conditional statement, or one transaction of them, whose affected-row count
/// decides the outcome — so concurrent requests can never both pass a check that
/// only one of them should.
/// </summary>
/// <remarks>
/// The only writer of <c>Users.IsTwoFactorEnabled</c> after an account is created:
/// <see cref="TryEnableAsync"/>, <see cref="TryDisableAsync"/> and
/// <see cref="TryResetAsync"/> write it in the same transaction as the two-factor
/// row, so the flag and the row cannot be left disagreeing by a request that
/// stopped half way.
/// </remarks>
public interface ITwoFactorStateStore
{
    /// <summary>
    /// Reads the user's two-factor row with the TOTP secret still encrypted.
    /// </summary>
    /// <returns>The row as read, or null when the user has none.</returns>
    Task<TwoFactorSnapshot?> GetSnapshotAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the account has a qualifying second factor (FA2): a two-factor row with
    /// <c>IsEnabled = 1</c> — never the account flag, which can disagree with it — or
    /// (S20) a live, user-verified passkey of the current RP ID. The one question every
    /// policy asks of the factor, kept in one statement.
    /// </summary>
    /// <remarks>
    /// The emailed code (S24) is never such a factor: its row has <c>IsEnabled = 0</c>
    /// by <c>CK_TwoFactorAuth_SingleFactor</c>, so an administrator whose only second
    /// factor is email is asked to enroll one that counts. This is the inventory: a passkey
    /// counts here whatever <c>Passkeys:Enabled</c> says (without an RP ID or the passkey
    /// schema, none does). The rules that must not lean on a passkey while passkeys do not
    /// run read the usable factors instead (S20, D-150-4: <c>UsableSecondFactors</c>).
    /// </remarks>
    Task<bool> HasEnabledFactorAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Which qualifying second factors the account has (FA2 (2-1)), by the same definition
    /// as <see cref="HasEnabledFactorAsync"/>, in one statement: what the MFA policies need
    /// to tell an account that can step up with its app from one whose only factor is a
    /// passkey.
    /// </summary>
    Task<QualifyingSecondFactors> GetQualifyingFactorsAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// The readiness of an application's recent users for its two-step requirement (S23,
    /// AM11): the distinct live accounts that started a session in the application at or
    /// after <paramref name="sinceUtc"/>, and how many of them have an enabled second factor
    /// by the same definition as <see cref="HasEnabledFactorAsync"/>, in one statement.
    /// </summary>
    /// <param name="applicationId">The application.</param>
    /// <param name="sinceUtc">The start of the window.</param>
    /// <param name="countPasskeys">
    /// Whether a passkey counts as a factor right now (S20, D-150-4): false while passkeys do
    /// not run, so the count matches what the requirement would ask. The app always counts.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<ApplicationMfaReadiness> GetApplicationMfaReadinessAsync(
        Guid applicationId, DateTime sinceUtc, bool countPasskeys, CancellationToken cancellationToken);

    /// <summary>
    /// Whether a role is held at platform scope by a live account that has no
    /// enabled second factor — by the same definition of "has a factor" as
    /// <see cref="HasEnabledFactorAsync"/>, in one statement. Adding a permission to
    /// such a role would hand platform authority to that account.
    /// </summary>
    /// <remarks>
    /// "Held at platform scope" is what the platform token reads: an active,
    /// unexpired assignment with no application, of an active role that belongs
    /// to no application, to an account that is not deleted.
    /// </remarks>
    /// <param name="roleId">The role.</param>
    /// <param name="countPasskeys">
    /// Whether a passkey counts as a factor right now (S20, D-150-4): false while passkeys do
    /// not run, so a holder whose only factor is a passkey is one without a factor.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<bool> HasPlatformRoleHolderWithoutFactorAsync(Guid roleId, bool countPasskeys, CancellationToken cancellationToken);

    /// <summary>
    /// Whether a role is held at platform scope, as
    /// <see cref="HasPlatformRoleHolderWithoutFactorAsync"/> counts it, by an account that has
    /// neither a password nor an authenticator app. A passkey does not count.
    /// </summary>
    Task<bool> HasPlatformRoleHolderWithoutPasswordOrAppAsync(Guid roleId, CancellationToken cancellationToken);

    /// <summary>
    /// How many accounts have the emailed code as their second factor (S24): the
    /// number email sending must not be switched off under without a warning.
    /// </summary>
    Task<int> CountEmailCodeFactorsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Counts one failed verification against the account before any code is
    /// checked, and locks the factor in the same statement when the count reaches
    /// <see cref="Entities.TwoFactorAuth.MaxFailedAttempts"/>. A correct code later
    /// settles the count back to zero; anything else leaves the failure counted.
    /// A count at <paramref name="hardLimit"/> reserves nothing at all, ever: the
    /// factor is hard-locked until it is reset, and a password reset does not
    /// touch this count.
    /// </summary>
    /// <param name="userId">The account whose factor is presented.</param>
    /// <param name="hardLimit">
    /// The consecutive-failure limit (Hard′), or null for none (the Legacy mode).
    /// The reservation that brings the count to it is the one that hard-locks.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The failure count including this reservation, or null when the factor is
    /// locked — for a while or for good — (or the user has no two-factor row) and
    /// nothing may be verified.
    /// </returns>
    Task<int?> TryReserveAttemptAsync(Guid userId, int? hardLimit, CancellationToken cancellationToken);

    /// <summary>
    /// The emailed code's own reservation (S24): counts one failed emailed code
    /// against the account before any is checked, in <c>EmailFailedAttempts</c>, and
    /// locks the emailed code alone — for a while at five, for good at
    /// <paramref name="hardLimit"/> — never the authenticator app or the recovery
    /// codes. A resend lowers nothing.
    /// </summary>
    /// <param name="userId">The account whose emailed code is presented.</param>
    /// <param name="hardLimit">The consecutive-failure limit (Hard′), or null for none.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The count including this reservation, or null when the emailed code is locked,
    /// or is not the account's factor, and nothing may be checked.
    /// </returns>
    Task<int?> TryReserveEmailCodeAttemptAsync(Guid userId, int? hardLimit, CancellationToken cancellationToken);

    /// <summary>
    /// Spends one recovery code outside sign-in, in one statement: the stored set is
    /// replaced only while it is still the one the code was checked against, which
    /// also settles the count its failures were charged to. The recovery of an
    /// account waiting for deletion spends its code this way (S24), before the
    /// request is cancelled, so an accepted code cannot be presented again.
    /// </summary>
    /// <returns>
    /// <see cref="LoginCommitOutcome.Committed"/> when the code was spent;
    /// <see cref="LoginCommitOutcome.FactorLost"/> when the set changed or no factor is left.
    /// </returns>
    Task<LoginCommitOutcome> TrySpendRecoveryCodeAsync(
        Guid userId,
        SecondFactorProof proof,
        CancellationToken cancellationToken);

    /// <summary>
    /// Clears the emailed code's count and lock: the exit a completed password reset
    /// opens (LK4 (c)), because the reset proves the same mailbox. The authenticator
    /// app's count is untouched.
    /// </summary>
    Task ClearEmailCodeLockAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Commits a verified sign-in in one transaction: consumes the challenge, then
    /// settles the factor — clearing the failure count and the lock; for a TOTP
    /// code claiming the time step it matched, and for a recovery code replacing
    /// the stored set only while it is still the one the proof was made against.
    /// Either both rows change or neither does.
    /// </summary>
    /// <returns>
    /// <see cref="LoginCommitOutcome.Committed"/>
    /// when both changed; otherwise the row that refused, and nothing was written:
    /// <see cref="LoginCommitOutcome.StepReused"/> when only the step held it back.
    /// </returns>
    Task<LoginCommitOutcome> TryCommitLoginAsync(
        Guid challengeId,
        Guid userId,
        SecondFactorProof proof,
        CancellationToken cancellationToken);

    /// <summary>
    /// The commit of <see cref="TryCommitLoginAsync"/> for a challenge of
    /// <paramref name="purpose"/>: a row of another purpose is never consumed. An
    /// emailed code is spent with its challenge and settles the emailed code's own
    /// count, and only while the challenge still holds the codes it was checked
    /// against (<see cref="LoginCommitOutcome.ChallengeLost"/> otherwise).
    /// </summary>
    Task<LoginCommitOutcome> TryCommitChallengeAsync(
        Guid challengeId,
        TwoFactorChallengePurpose purpose,
        Guid userId,
        SecondFactorProof proof,
        CancellationToken cancellationToken);

    /// <summary>
    /// Claims the time step a correct TOTP code matched, outside sign-in — with the
    /// same single statement the sign-in commit uses: it settles an enabled factor
    /// only while the step is newer than the last one accepted, so a code that
    /// switched a factor off, or recovered an account, cannot be presented again.
    /// </summary>
    /// <param name="userId">The user whose factor the code was checked against.</param>
    /// <param name="step">The absolute time step the code matched.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <see cref="LoginCommitOutcome.Committed"/>
    /// when the step was claimed; <see cref="LoginCommitOutcome.StepReused"/> when it
    /// was not newer; <see cref="LoginCommitOutcome.FactorLost"/> when the factor is
    /// gone or switched off.
    /// </returns>
    Task<LoginCommitOutcome> TryClaimTotpStepAsync(
        Guid userId,
        long step,
        CancellationToken cancellationToken);

    /// <summary>
    /// Stores a freshly generated TOTP secret on the user's pending (not enabled)
    /// two-factor row: rotated in place when there is one, so its failure count and
    /// lock stay as they are; inserted when there is none.
    /// </summary>
    /// <param name="userId">The user setting up two-factor authentication.</param>
    /// <param name="protectedSecretKey">The new secret, already encrypted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// True when the pending secret is stored; false when the factor is enabled,
    /// and nothing was written.
    /// </returns>
    Task<bool> TryStorePendingSecretAsync(
        Guid userId,
        string protectedSecretKey,
        CancellationToken cancellationToken);

    /// <summary>
    /// Switches the factor on in one transaction: spends the emailed code when the
    /// bind needed one, enables the pending row — only while it still holds the
    /// secret the code was checked against — storing the recovery codes and
    /// claiming the code's time step, then sets the account flag. Either all of
    /// them change or none does.
    /// </summary>
    /// <param name="userId">The user switching the factor on.</param>
    /// <param name="protectedSecretSeen">
    /// The secret exactly as read before the code was checked: the stored ciphertext,
    /// never a re-encryption, which would not compare equal.
    /// </param>
    /// <param name="recoveryCodesJson">The hashed recovery codes to store.</param>
    /// <param name="step">The absolute time step the code matched.</param>
    /// <param name="bindCodeId">
    /// The emailed code that proved the mailbox before this first factor, already
    /// checked and holding a reserved attempt; null when the bind needed none. It is
    /// consumed first, inside the transaction, so it is spent only by a bind that
    /// commits.
    /// </param>
    /// <param name="sessionUpgrade">
    /// The caller's own session and SSO session, which the authenticator code just
    /// proved inside: the method is OR-ed into both in the same transaction, so the
    /// next refresh of this session counts the factor. Either may match no row — the
    /// session row is written on a path allowed to fail, and the cookie may not
    /// reach the API — which is logged and does not stop the factor switching on.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <see cref="LoginCommitOutcome.Committed"/>
    /// when all changed; <see cref="LoginCommitOutcome.ChallengeLost"/> when the emailed
    /// code was spent first by another request; <see cref="LoginCommitOutcome.AlreadyEnabled"/>
    /// when the factor is on already; <see cref="LoginCommitOutcome.FactorLost"/> when the
    /// pending row is gone or holds another secret. Nothing was written unless the
    /// factor was switched on.
    /// </returns>
    Task<LoginCommitOutcome> TryEnableAsync(
        Guid userId,
        string protectedSecretSeen,
        string recoveryCodesJson,
        long step,
        Guid? bindCodeId,
        SessionUpgrade sessionUpgrade,
        CancellationToken cancellationToken);

    /// <summary>
    /// Commits a step-up — a second factor proved inside a signed-in session — in
    /// one transaction: settles the factor exactly as a sign-in commit does (the
    /// TOTP step claim, or the recovery-code set replaced while it is the one the
    /// proof was made against), then OR-s the proven method into the caller's
    /// session row, which must still be live and the caller's, and into its SSO
    /// session when the cookie arrived. A missing SSO session is logged, not refused.
    /// </summary>
    /// <param name="userId">The user stepping up.</param>
    /// <param name="proof">What the presented code proved.</param>
    /// <param name="sessionUpgrade">The session (and SSO session) to upgrade.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <see cref="LoginCommitOutcome.Committed"/>
    /// when the factor settled and the session was upgraded; otherwise nothing was
    /// written: <see cref="LoginCommitOutcome.StepReused"/> when a TOTP step was not
    /// newer, <see cref="LoginCommitOutcome.RecoveryCodesChanged"/> when the
    /// recovery-code set changed, <see cref="LoginCommitOutcome.FactorLost"/> when no
    /// enabled factor is left, <see cref="LoginCommitOutcome.SessionLost"/> when the
    /// session ended first.
    /// </returns>
    Task<LoginCommitOutcome> TryCommitStepUpAsync(
        Guid userId,
        SecondFactorProof proof,
        SessionUpgrade sessionUpgrade,
        CancellationToken cancellationToken);

    /// <summary>
    /// Commits one proof a signed-in person gave with no new sign-in, in one transaction: spends
    /// what it spends (the emailed code, the authenticator step, the recovery code), then stamps
    /// the session with the proof and raises it and its SSO session by what was proved.
    /// </summary>
    /// <param name="userId">The account proving itself.</param>
    /// <param name="commit">What was proved, what to spend and the session to stamp.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <see cref="LoginCommitOutcome.Committed"/> when all of it was written; otherwise nothing
    /// was: <see cref="LoginCommitOutcome.ChallengeLost"/> when a concurrent request spent the
    /// emailed code or a newer send replaced it, <see cref="LoginCommitOutcome.StepReused"/> when a
    /// TOTP step was not newer, <see cref="LoginCommitOutcome.RecoveryCodesChanged"/> when the
    /// recovery-code set changed, <see cref="LoginCommitOutcome.FactorLost"/> when the factor is
    /// gone, <see cref="LoginCommitOutcome.SessionLost"/> when the session ended first.
    /// </returns>
    Task<LoginCommitOutcome> TryCommitSessionProofAsync(
        Guid userId,
        SessionProofCommit commit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Switches the factor off in one transaction: deletes the enabled row — for a
    /// TOTP proof only while the code's step is newer than the last one accepted,
    /// for a recovery code only while the stored set is the one it was checked
    /// against — then clears the account flag, whatever it said, which also repairs
    /// a flag that disagreed with the row. Either both change or neither does.
    /// </summary>
    /// <remarks>
    /// With <paramref name="keepWhilePasskeysLive"/> (email off), the transaction reads the
    /// account's live passkeys of the RP ID in force: one keeps the factor (REVIEW-FIXES 150 F19).
    /// It holds the account's lock, which a passkey registration takes too, so of the two at the
    /// same moment the second sees what the first left.
    /// </remarks>
    /// <param name="userId">The user switching the factor off.</param>
    /// <param name="proof">What the presented code proved.</param>
    /// <param name="keepWhilePasskeysLive">Whether email is off, so a live passkey keeps the factor.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <see cref="LoginCommitOutcome.Committed"/>
    /// when both changed; otherwise nothing was written, and the outcome names why:
    /// <see cref="LoginCommitOutcome.FactorLost"/> when no enabled factor is left,
    /// <see cref="LoginCommitOutcome.StepReused"/> when a TOTP step was not newer,
    /// <see cref="LoginCommitOutcome.RecoveryCodesChanged"/> when the recovery-code set changed,
    /// <see cref="LoginCommitOutcome.PasskeysStillLive"/> when a passkey keeps the factor.
    /// </returns>
    Task<LoginCommitOutcome> TryDisableAsync(
        Guid userId,
        SecondFactorProof proof,
        bool keepWhilePasskeysLive,
        CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the recovery codes in one transaction: settles the factor exactly
    /// as a sign-in commit does (the TOTP step claim, or the presented recovery code
    /// spent), then writes the new set — only while the stored set is still the
    /// one this request saw, so of two concurrent regenerations only one set
    /// survives and only its codes are ever shown (contract A3g).
    /// </summary>
    /// <param name="userId">The user regenerating the codes.</param>
    /// <param name="proof">What the presented code proved.</param>
    /// <param name="codesSeen">
    /// The stored set exactly as read before the code was checked. For a
    /// recovery-code proof the set the new one replaces is the proof's own (the
    /// set without the code just spent), so this is used for a TOTP proof only.
    /// </param>
    /// <param name="newCodesJson">The hashed new set.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <see cref="LoginCommitOutcome.Committed"/>
    /// when the new set is stored; otherwise nothing was written:
    /// <see cref="LoginCommitOutcome.StepReused"/> when a TOTP step was not newer,
    /// <see cref="LoginCommitOutcome.RecoveryCodesChanged"/> when the stored set changed
    /// first, <see cref="LoginCommitOutcome.FactorLost"/> when no enabled factor is left.
    /// </returns>
    Task<LoginCommitOutcome> TryRegenerateCodesAsync(
        Guid userId,
        SecondFactorProof proof,
        string? codesSeen,
        string newCodesJson,
        CancellationToken cancellationToken);

    /// <summary>
    /// Starts moving the factor to a new authenticator, in one transaction: settles
    /// the factor exactly as a sign-in commit does, then stores the new secret
    /// beside the current one, timed from now. The current secret keeps working
    /// until the new one is confirmed; a second start replaces the waiting secret.
    /// </summary>
    /// <param name="userId">The user replacing the authenticator.</param>
    /// <param name="proof">What the presented code proved, against the CURRENT factor.</param>
    /// <param name="protectedPendingSecret">The new secret, already encrypted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// As for <see cref="TryRegenerateCodesAsync"/>, with nothing written unless the
    /// new secret was stored.
    /// </returns>
    Task<LoginCommitOutcome> TryBeginReplacementAsync(
        Guid userId,
        SecondFactorProof proof,
        string protectedPendingSecret,
        CancellationToken cancellationToken);

    /// <summary>
    /// Confirms the new authenticator in one statement (contract A3f): the waiting
    /// secret becomes the factor's secret, with a new set of recovery codes and the
    /// confirming code's time step — only while the waiting secret is the one the
    /// code was checked against and younger than
    /// <see cref="Entities.TwoFactorAuth.PendingReplacementLifetimeMinutes"/> by the
    /// database's own clock, and while the stored recovery codes are still the set
    /// this request saw (A3g's predicate): of a confirmation and a regeneration at
    /// once, one set survives and the loser's codes are never shown. Clearing the
    /// waiting secret makes the confirmation single-use.
    /// </summary>
    /// <param name="userId">The user confirming the new authenticator.</param>
    /// <param name="pendingSecretSeen">The waiting secret exactly as read: the stored ciphertext.</param>
    /// <param name="step">The absolute time step the new authenticator's code matched.</param>
    /// <param name="recoveryCodesSeen">The stored recovery codes as this request read them; null matches null.</param>
    /// <param name="recoveryCodesJson">The hashed new recovery codes.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <see cref="LoginCommitOutcome.Committed"/> when the new secret is in place;
    /// otherwise nothing was written: <see cref="LoginCommitOutcome.ChallengeLost"/>
    /// when the waiting secret was confirmed, replaced or expired first, or the
    /// recovery codes changed meanwhile, <see cref="LoginCommitOutcome.FactorLost"/>
    /// when no enabled factor is left.
    /// </returns>
    Task<LoginCommitOutcome> TryConfirmReplacementAsync(
        Guid userId,
        string pendingSecretSeen,
        long step,
        string? recoveryCodesSeen,
        string recoveryCodesJson,
        CancellationToken cancellationToken);

    /// <summary>
    /// Makes the emailed code the account's second factor (S24), in one transaction:
    /// spends the enrollment challenge and its codes — only while it still holds the
    /// codes the presented one was checked against — then writes the factor row as
    /// <see cref="EmailCodeBinding.FactorSeen"/> left it: inserts it when there was
    /// none, otherwise clears the authenticator app's secret, its waiting secret and
    /// its step and marks the emailed code bound, only while the row is still the one
    /// read (CK_TwoFactorAuth_SingleFactor: the two are never bound together). New
    /// recovery codes are stored, unqualified, only when the row had none; codes the
    /// row already held keep their qualification. Then the account flag is set.
    /// </summary>
    /// <returns>
    /// <see cref="LoginCommitOutcome.Committed"/> when the emailed code is bound;
    /// otherwise nothing was written: <see cref="LoginCommitOutcome.ChallengeLost"/>
    /// when the code was spent or replaced first, <see cref="LoginCommitOutcome.FactorLost"/>
    /// when the factor row changed after it was read.
    /// </returns>
    Task<LoginCommitOutcome> TryBindEmailCodeAsync(EmailCodeBinding binding, CancellationToken cancellationToken);

    /// <summary>
    /// Switches the emailed code off (S24), in one transaction: spends the proof —
    /// an emailed code with its challenge, or a recovery code while the stored set is
    /// the one it was checked against — then deletes the row, only while its factor
    /// is still the emailed code, and clears the account flag.
    /// </summary>
    /// <returns>
    /// <see cref="LoginCommitOutcome.Committed"/> when the factor is gone; otherwise
    /// nothing was written: <see cref="LoginCommitOutcome.ChallengeLost"/> when the
    /// emailed code was spent or replaced first,
    /// <see cref="LoginCommitOutcome.RecoveryCodesChanged"/> when the recovery-code set
    /// changed first, <see cref="LoginCommitOutcome.FactorLost"/> when the emailed code
    /// is no longer the account's factor.
    /// </returns>
    Task<LoginCommitOutcome> TryRemoveEmailCodeAsync(
        Guid userId,
        SecondFactorProof proof,
        CancellationToken cancellationToken);

    /// <summary>
    /// Switches the authenticator app on in place of the emailed code (S24, D-T34 B),
    /// in one transaction: spends the bind code when the bind needed one, then the
    /// replacement proof (an emailed code with its challenge, or a recovery code),
    /// then enables the row — only while its factor is still the emailed code and it
    /// holds the secret the authenticator code was checked against — clearing the
    /// emailed code's columns, storing the new recovery codes as qualified and
    /// claiming the code's step; then sets the account flag and upgrades the session
    /// as <see cref="TryEnableAsync"/> does.
    /// </summary>
    /// <returns>
    /// <see cref="LoginCommitOutcome.Committed"/>
    /// when the app replaced the emailed code; otherwise nothing was written:
    /// <see cref="LoginCommitOutcome.ChallengeLost"/> when a code was spent or
    /// replaced first, <see cref="LoginCommitOutcome.RecoveryCodesChanged"/> when the
    /// recovery-code set changed first, <see cref="LoginCommitOutcome.FactorLost"/> when
    /// the row is no longer the emailed code's or holds another secret.
    /// </returns>
    Task<LoginCommitOutcome> TryReplaceEmailCodeWithTotpAsync(
        Guid userId,
        SecondFactorProof replacementProof,
        string protectedSecretSeen,
        string recoveryCodesJson,
        long step,
        Guid? bindCodeId,
        SessionUpgrade sessionUpgrade,
        CancellationToken cancellationToken);

    /// <summary>
    /// Removes the user's second factor whatever state it is in — enabled, pending,
    /// locked, or absent — and clears the account flag, in one transaction. The
    /// administrator's way back for an account that lost every way to prove it;
    /// the only lifecycle change that needs no proof, which is why the caller
    /// checks the actor's authority over the account first.
    /// </summary>
    /// <remarks>
    /// One method, so that a later factor (an emailed one, passkeys) is removed in
    /// the same transaction by adding a statement here. The account's open
    /// challenges of every purpose — a sign-in, switching the emailed code on or off,
    /// a recovery — end in the same transaction (S24): none of them may outlive the
    /// factor they were opened against. Every live passkey of the account, of any RP ID,
    /// is revoked in it too (S20, PK12), and returned, so the caller raises one event each.
    /// </remarks>
    /// <param name="userId">The account whose factor is removed.</param>
    /// <param name="resetBy">The administrator removing it, recorded on the account row.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The passkeys the reset revoked when the account row was found and the change
    /// committed; null when the account row was not found and nothing changed.
    /// </returns>
    Task<TwoFactorResetResult?> TryResetAsync(Guid userId, Guid resetBy, CancellationToken cancellationToken);
}

/// <summary>An administrator's reset that committed (M8(4)).</summary>
/// <param name="RevokedPasskeys">The passkeys it revoked, as they were revoked: none when the account had none.</param>
public sealed record TwoFactorResetResult(IReadOnlyList<UserPasskey> RevokedPasskeys);

/// <summary>
/// One request to make the emailed code the account's second factor: the enrollment
/// challenge whose code was checked, and the factor row as it was read.
/// </summary>
/// <param name="UserId">The account binding the emailed code.</param>
/// <param name="ChallengeId">The enrollment challenge whose code was checked.</param>
/// <param name="EmailCodesSeen">The challenge's code hashes as read: never a code.</param>
/// <param name="FactorSeen">The factor row as read; null when the account had none.</param>
/// <param name="NewRecoveryCodesJson">
/// The hashed recovery codes to store, unqualified, when the row has none; null keeps
/// the codes the row holds and their qualification.
/// </param>
public sealed record EmailCodeBinding(
    Guid UserId,
    Guid ChallengeId,
    string EmailCodesSeen,
    TwoFactorSnapshot? FactorSeen,
    string? NewRecoveryCodesJson)
{
    // The hashes are of single-use secrets: they stay out of every log line.
    public override string ToString() =>
        $"EmailCodeBinding {{ UserId = {UserId}, ChallengeId = {ChallengeId} }}";
}
