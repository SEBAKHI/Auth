using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;
using ErrorOr;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// Repository interface for user operations.
/// </summary>
public interface IUserRepository
{
    /// <summary>
    /// Gets a user by their unique identifier. Soft-deleted users are excluded.
    /// </summary>
    Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Gets a user by their unique identifier, including soft-deleted users.
    /// Intended for administrative flows that operate on deleted accounts
    /// (permanent deletion); operational reads must use <see cref="GetByIdAsync"/>.
    /// </summary>
    Task<User?> GetByIdIncludeDeletedAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the users matching the given identifiers in a single round-trip.
    /// </summary>
    /// <remarks>
    /// Intended for display-name resolution of audit fields, so soft-deleted
    /// users are included — historical records keep resolving to a name.
    /// Missing identifiers are simply absent from the result.
    /// </remarks>
    Task<IReadOnlyList<User>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the minimal recipient projection of every account eligible for a
    /// platform-wide notice: active, not soft-deleted, email confirmed.
    /// Intentionally a projection — bulk sends must not hydrate full entities
    /// (or decrypt phone numbers) for the whole user base.
    /// </summary>
    Task<IReadOnlyList<(Guid Id, string Email, string? DisplayName, string? FirstName, string? PreferredLanguage)>>
        GetActiveNotificationRecipientsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Gets a user by their email address.
    /// </summary>
    Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken);

    /// <summary>
    /// Gets a user by their email address, including soft-deleted users.
    /// Intended for the deletion recovery flow and the pending-deletion login
    /// signal; operational reads must use <see cref="GetByEmailAsync"/>.
    /// </summary>
    Task<User?> GetByEmailIncludeDeletedAsync(string email, CancellationToken cancellationToken);

    /// <summary>
    /// Checks if an email address is reserved (used by any user, including soft-deleted users).
    /// </summary>
    /// <remarks>
    /// <para>
    /// This method intentionally includes soft-deleted users to enforce the email reservation policy.
    /// Once an email is used, it remains reserved forever and cannot be reused by new accounts.
    /// </para>
    /// <para>
    /// This follows enterprise identity management best practices (Microsoft, Google) to prevent:
    /// <list type="bullet">
    ///   <item><description>Identity confusion (new user receiving old user's communications)</description></item>
    ///   <item><description>Audit trail corruption (same email mapping to different users over time)</description></item>
    ///   <item><description>Legal/compliance issues with eDiscovery and data retention</description></item>
    /// </list>
    /// </para>
    /// <para>
    /// Note: This differs from <see cref="GetByEmailAsync"/> which only returns active users.
    /// </para>
    /// </remarks>
    /// <param name="email">The email address to check.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if the email is reserved (used by any user); otherwise, <c>false</c>.</returns>
    Task<bool> ExistsByEmailAsync(string email, CancellationToken cancellationToken);

    /// <summary>
    /// The little a notification to an address's owner needs: who they are and
    /// what language they read. Deliberately not <see cref="GetByEmailAsync"/>:
    /// that one hydrates the whole aggregate and decrypts the phone number on
    /// the way, and it hides soft-deleted rows. This one reads three columns,
    /// decrypts nothing, and returns soft-deleted rows too — an address whose
    /// Users row still exists in any state cannot be registered again, so for
    /// a registration attempt it is "existing" whatever the row's status.
    /// </summary>
    /// <returns>The identity, or null when no Users row carries the address.</returns>
    Task<UserNotificationIdentity?> GetNotificationIdentityByEmailAsync(string email, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a user whose address was proved by a verify-first registration
    /// code, in ONE transaction with the proof: the pending row is locked, the
    /// code is checked against it once more (without charging an attempt —
    /// the attempt gate ran in the step before), the account row is inserted
    /// with the same statement every other door uses, and the pending row is
    /// stamped consumed. A code that no longer matches (the row was rotated
    /// or consumed under our feet) or a row that is gone or expired refuses
    /// the whole thing; a unique violation on the account row does the same
    /// and says so.
    /// </summary>
    /// <param name="user">The account to write, already confirmed.</param>
    /// <param name="pendingRegistrationId">The pending row the code was checked against.</param>
    /// <param name="otp">The code, presented again by the caller.</param>
    Task<VerifiedUserCreationOutcome> CreateVerifiedAsync(User user, Guid pendingRegistrationId, string otp, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a new user.
    /// </summary>
    Task<User> CreateAsync(User user, CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="CreateAsync"/>, unless an account already holds the address: false then, and nothing
    /// written. The unique index decides, so two requests adding the same address at once leave one
    /// account and one refusal, never an error.
    /// </summary>
    Task<bool> TryCreateAsync(User user, CancellationToken cancellationToken);

    /// <summary>
    /// Saves a person's profile: the names, the phone number, the picture, the language, the time zone,
    /// the theme and the modified stamps. No other column, whatever the entity holds: each of the others
    /// has a statement of its own, so a save built from an earlier read undoes none of them.
    /// </summary>
    Task UpdateAsync(User user, CancellationToken cancellationToken);

    /// <summary>
    /// Soft-deletes a user by their identifier (sets IsDeleted; the row and its
    /// history remain, and the email stays reserved).
    /// </summary>
    Task DeleteAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Clears the soft-delete flag (grace-period account recovery). Only the
    /// recovery flow may call this, after the deletion request was cancelled.
    /// </summary>
    Task RestoreAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Permanently removes a soft-deleted user and every dependent record
    /// (sessions, tokens, role/permission assignments, organization
    /// memberships, notifications, and the user's audit trail) in a single
    /// transaction. Actor references on records that belong to other entities
    /// are reattributed to the system account so no orphaned references remain.
    /// </summary>
    /// <returns>
    /// <c>true</c> when the user was purged; <c>false</c> when no soft-deleted
    /// user with the given id exists (nothing was changed).
    /// </returns>
    /// <remarks>
    /// Staged destruction: writes the zero-PII tombstone (a PERMANENT
    /// identifier reservation — deleted emails/usernames are never recycled),
    /// crypto-shreds the per-user encryption key, anonymizes the audit and
    /// login-attempt history in place, cascades every owned row and finally
    /// removes the account row. Terminal AccountDeletionRequests rows are
    /// retained untouched as destruction evidence.
    /// </remarks>
    Task<bool> HardDeleteAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the users <paramref name="filter"/> keeps, with pagination.
    /// <paramref name="sortBy"/> accepts the allow-listed field names in
    /// <see cref="Constants.SortFields.Users"/>; null keeps the default order.
    /// </summary>
    Task<(IReadOnlyList<User> Users, int TotalCount)> GetPagedAsync(
        int pageNumber,
        int pageSize,
        ReadModels.Access.UserListFilter filter,
        string? sortBy,
        Enums.SortDirection sortDirection,
        CancellationToken cancellationToken);

    // The lock columns (Status, FailedLoginAttempts, LockoutEndUtc) are written by
    // the five statements below and by the insert, and by nothing else: never by
    // UpdateAsync, whose entity may be minutes old. Each returns what it did, read
    // from its own OUTPUT clause, or null when no row matched.

    /// <summary>
    /// Records a completed sign-in: the last-login time and address. When
    /// <paramref name="passwordProven"/> is true the same statement also lifts an
    /// automatic lock (timed, hard or lapsed) and zeroes the failure count; an
    /// administrator's lock is never touched. When false, the lock columns are not
    /// written at all — a provider, an emailed code or a token exchange proves
    /// nothing about the password.
    /// </summary>
    /// <returns>
    /// The lock transition and the last sign-in time the statement replaced, both from
    /// its own OUTPUT; null when no row matched.
    /// </returns>
    Task<RecordedSignIn?> RecordSuccessfulLoginAsync(
        Guid userId, string? ipAddress, bool passwordProven, CancellationToken cancellationToken);

    /// <summary>
    /// Counts one wrong password, in one statement, in this precedence: reaching
    /// <paramref name="hardLimit"/> (or already hard) locks with no expiry; else
    /// every <paramref name="lockThreshold"/>-th consecutive failure locks for
    /// <paramref name="lockoutDuration"/>; else a lapsed lock is repaired to active.
    /// A null <paramref name="hardLimit"/> starts no new hard lock. Rows that are
    /// deleted, inactive, pending or under a live administrator's lock are not
    /// counted.
    /// </summary>
    Task<AccountLockTransition?> RecordFailedLoginAsync(
        Guid userId, int? hardLimit, int lockThreshold, TimeSpan lockoutDuration, CancellationToken cancellationToken);

    /// <summary>
    /// Lifts an automatic lock (timed, hard or lapsed) and zeroes the failure count,
    /// after a completed password reset or change. An administrator's lock, other
    /// statuses and the second factor's counter are not touched.
    /// </summary>
    Task<AccountLockTransition?> ClearAutomaticLockAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Returns a lapsed lock (expiry passed) to active. The failure count is kept,
    /// so the next lock still counts toward the hard limit, unless
    /// <paramref name="resetFailureCount"/> is true (the legacy mode).
    /// </summary>
    Task<AccountLockTransition?> RepairLapsedLockAsync(
        Guid userId, bool resetFailureCount, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the three lock columns of an account that is not deleted, and nothing
    /// else: the cheap re-read a sign-in makes after its password hash, to judge
    /// the lock as it is now rather than as it was read. Null when the row is gone.
    /// </summary>
    Task<AccountLockState?> GetLockStateAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Writes an administrator's status action: the status, and the count and
    /// expiry when the change resets them. Deleted accounts are not touched.
    /// </summary>
    Task SetAccountStatusAsync(
        Guid userId, AccountStatusChange change, Guid modifiedBy, CancellationToken cancellationToken);

    /// <summary>
    /// Moves an account between the team and the people who use the applications: the type and the
    /// modified stamps, no other column.
    /// </summary>
    /// <returns>False when the row holds that type already, or is gone: nothing changed.</returns>
    Task<bool> SetAccountTypeAsync(Guid userId, AccountType accountType, Guid modifiedBy, CancellationToken cancellationToken);

    /// <summary>
    /// Opens a change that can take away the last full administrator: takes the one
    /// lock every such change takes, then reads every platform grant of <c>*</c> under
    /// it. The lock is held until the change is committed or disposed.
    /// </summary>
    Task<IAccountAuthorityChange> BeginAuthorityChangeAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a password its owner proved, and ends the sessions that go with it, in one transaction
    /// under the owner's lock (OI-114): both or neither.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only while the account still has the <see cref="User.PasswordChangedAt"/> of
    /// <paramref name="user"/>: of two changes that proved the same password one wins, and a change begun
    /// before a reset does not write over it.
    /// </para>
    /// <para>
    /// In the same transaction the open second steps of a sign-in end, the outgoing password joins the
    /// history, <c>LastPasswordChangeUtc</c> is stamped and <c>MustChangePassword</c> cleared.
    /// </para>
    /// </remarks>
    /// <param name="user">The account as it was read with the hash the current password was verified against.</param>
    /// <param name="passwordHash">The new password, hashed.</param>
    /// <param name="ending">The sessions that end with it; null when every session stays.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The sessions it ended; or <c>User.InvalidCurrentPassword</c>, with nothing written, when the password
    /// was replaced or removed since the account was read.
    /// </returns>
    Task<ErrorOr<IReadOnlyList<UserSession>>> ChangePasswordAsync(
        User user, string passwordHash, SessionEnding? ending, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a password, or sets the first one, by a reset link, in one transaction under the owner's
    /// lock (OI-114): the link is spent, every open challenge of the account ends, whatever its purpose
    /// (OI-220 (3)), and so do the sessions; then the password is written, as
    /// <see cref="ChangePasswordAsync"/> writes it. If any of it fails nothing is changed and the link is
    /// still valid.
    /// </summary>
    /// <param name="userId">The account the link belongs to.</param>
    /// <param name="resetTokenId">The link. Of two submissions of one link, only one spends it (OI-31).</param>
    /// <param name="passwordHash">The new password, hashed.</param>
    /// <param name="ending">The sessions that end with it; null when every session stays.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The sessions it ended; or <c>PasswordReset.InvalidOrExpiredToken</c>, with nothing written, when
    /// another submission spent the link.
    /// </returns>
    Task<ErrorOr<IReadOnlyList<UserSession>>> ResetPasswordAsync(
        Guid userId, Guid resetTokenId, string passwordHash, SessionEnding? ending, CancellationToken cancellationToken);

    /// <summary>
    /// Re-hashes the SAME password under new parameters (a sign-in found its hash
    /// stale). Not a password change: <c>LastPasswordChangeUtc</c> and
    /// <c>MustChangePassword</c> are left as they are, because the change stamp is
    /// what the administrator's second-factor reset gate trusts as the owner's own
    /// act (X12, LK4 (4)) — and a sign-in with a known password is anybody's act.
    /// Written only while the stored hash is still <paramref name="verifiedHash"/>:
    /// a password reset or change that landed while the sign-in hashed is kept, and
    /// the re-hash quietly changes nothing.
    /// </summary>
    /// <param name="verifiedHash">The stored hash the sign-in verified the password against.</param>
    /// <param name="passwordHash">The same password, hashed under the current parameters.</param>
    Task RehashPasswordAsync(Guid userId, string verifiedHash, string passwordHash, CancellationToken cancellationToken);

    /// <summary>
    /// Confirms a user's email address, and writes nothing else: no password column, so a
    /// reset landing at the same moment is never written over.
    /// </summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="modifiedBy">Who confirmed the email.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task ConfirmEmailAsync(Guid userId, Guid modifiedBy, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the account's password at its owner's request (OI-215, D-215-3), only
    /// while the stored hash is still <paramref name="readPasswordHash"/> and the
    /// address confirmed, and stamps the change, as a password change does; the
    /// removed hash goes into the password history in the same transaction. A reset
    /// or change that landed in between is kept: nothing is written. The open second
    /// steps of a sign-in and the sessions of <paramref name="ending"/> end with it, in
    /// that transaction and under the owner's lock (OI-114).
    /// </summary>
    /// <returns>
    /// The sessions it ended; or <c>Auth.ReauthenticationRequired</c>, with nothing written, when the
    /// password was not removed.
    /// </returns>
    Task<ErrorOr<IReadOnlyList<UserSession>>> RemovePasswordAsync(
        Guid userId, string readPasswordHash, SessionEnding ending, CancellationToken cancellationToken);

    /// <summary>
    /// How many live accounts can sign in only with an emailed code (OI-215): no
    /// password and no linked provider. The number the console shows before email
    /// sending is switched off. A count, never a list.
    /// </summary>
    Task<int> CountEmailCodeOnlyAccountsAsync(CancellationToken cancellationToken);

    #region User Roles

    /// <summary>
    /// Gets all role assignments for a user.
    /// </summary>
    Task<IReadOnlyList<UserRole>> GetUserRolesAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets a specific role assignment for a user.
    /// </summary>
    Task<UserRole?> GetUserRoleAsync(Guid userId, Guid roleId, Guid? applicationId, CancellationToken cancellationToken);

    /// <summary>
    /// Assigns a role to a user.
    /// </summary>
    Task<UserRole> AssignRoleAsync(UserRole userRole, CancellationToken cancellationToken);

    // Removing one role assignment is IAccountAuthorityChange.RemoveRoleAsync, and
    // nothing here: a removal can take the last full administrator's *, so it runs
    // only under the lock that change holds.

    #endregion

    #region User Permissions (Direct Grants)

    /// <summary>
    /// Gets all direct permission grants for a user.
    /// </summary>
    Task<IReadOnlyList<UserPermission>> GetUserPermissionsAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets a specific permission grant for a user.
    /// </summary>
    Task<UserPermission?> GetUserPermissionAsync(Guid userId, Guid permissionId, Guid? applicationId, CancellationToken cancellationToken);

    /// <summary>
    /// Grants a permission directly to a user, at the grant's scope: restores the row
    /// of the same (user, permission, application) when one exists, expired or
    /// deactivated, and inserts one otherwise. The one writer of a direct grant.
    /// </summary>
    Task<UserPermission> GrantPermissionAsync(UserPermission userPermission, CancellationToken cancellationToken);

    // Revoking one direct grant is IAccountAuthorityChange.RevokePermissionAsync, for
    // the same reason as removing a role.

    #endregion
}

/// <summary>
/// What a message to an address's owner needs to know about them, and nothing
/// else. See <see cref="IUserRepository.GetNotificationIdentityByEmailAsync"/>.
/// </summary>
/// <param name="Id">The Users row.</param>
/// <param name="DisplayName">The stored full name; may be blank.</param>
/// <param name="PreferredLanguage">The language the owner reads notifications in.</param>
/// <param name="IsDeleted">Whether the row is soft-deleted. Informational: the caller treats every row as existing.</param>
public sealed record UserNotificationIdentity(
    Guid Id,
    string? DisplayName,
    string PreferredLanguage,
    bool IsDeleted);

/// <summary>
/// A change that can leave the platform without a full administrator — an account
/// holding <c>*</c> locked, deactivated or deleted, a platform <c>*</c> removed from
/// one, or a permission removed from a role — made under one database lock that
/// every such change takes,
/// from the read of <see cref="FullAdministratorGrants"/> to <see cref="Commit"/>.
/// Two of them therefore never decide on the same count: whichever runs second reads
/// what the first left.
/// </summary>
/// <remarks>
/// Disposing without <see cref="Commit"/> undoes every write made through it and
/// releases the lock. Nothing that waits on someone else — a publish, an email —
/// belongs inside it.
/// </remarks>
public interface IAccountAuthorityChange : IAsyncDisposable
{
    /// <summary>Every platform grant of <c>*</c>, read under the lock.</summary>
    IReadOnlyList<FullAdministratorGrant> FullAdministratorGrants { get; }

    /// <summary>
    /// Removes the one role assignment named by user, role and scope; a null
    /// <paramref name="applicationId"/> is the platform-wide assignment. The only way
    /// to remove one.
    /// </summary>
    /// <returns>Whether an assignment was removed; false when none matched.</returns>
    Task<bool> RemoveRoleAsync(Guid userId, Guid roleId, Guid? applicationId, CancellationToken cancellationToken);

    /// <summary>
    /// Revokes the one direct grant named by user, permission and scope; a null
    /// <paramref name="applicationId"/> is the platform-wide grant. The only way to
    /// revoke one.
    /// </summary>
    /// <returns>Whether a grant was revoked; false when none matched.</returns>
    Task<bool> RevokePermissionAsync(Guid userId, Guid permissionId, Guid? applicationId, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the permission from the role, and so from every holder of the role at
    /// once. The only way to remove one.
    /// </summary>
    /// <returns>Whether the role held it; false when nothing matched.</returns>
    Task<bool> RevokeFromRoleAsync(Guid roleId, Guid permissionId, CancellationToken cancellationToken);

    /// <inheritdoc cref="IUserRepository.SetAccountStatusAsync"/>
    Task SetAccountStatusAsync(
        Guid userId, AccountStatusChange change, Guid modifiedBy, CancellationToken cancellationToken);

    /// <inheritdoc cref="IUserRepository.DeleteAsync"/>
    Task DeleteAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Makes every write final and releases the lock.</summary>
    void Commit();
}

/// <summary>
/// How <see cref="IUserRepository.CreateVerifiedAsync"/> ended.
/// </summary>
public enum VerifiedUserCreationOutcome
{
    /// <summary>The account row exists and the pending row is consumed.</summary>
    Created,

    /// <summary>
    /// No live pending row matched the code under the lock: gone, expired,
    /// rotated, or consumed since the caller's check. Nothing was written.
    /// </summary>
    CodeRejected,

    /// <summary>
    /// The account row collided with an existing one on the address. Nothing
    /// was written and the pending row is left as it was.
    /// </summary>
    DuplicateEmail
}
