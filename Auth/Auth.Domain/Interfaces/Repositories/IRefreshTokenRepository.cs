using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.ReadModels.Authentication;
using Auth.Domain.ValueObjects;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// Repository interface for refresh token operations.
/// </summary>
public interface IRefreshTokenRepository
{
    /// <summary>
    /// Gets a refresh token by its ID.
    /// </summary>
    Task<RefreshToken?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Gets a refresh token by any fingerprint the presented token may be stored
    /// under (every key the keyring still accepts for refresh tokens).
    /// </summary>
    Task<RefreshToken?> GetByTokenHashAsync(CredentialHashCandidates candidates, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the refresh token stored under exactly this fingerprint: the row another
    /// row's replacement pointer names. Used by the rotation replay grace, which must
    /// find the replacement as it was stored, whatever key issued it.
    /// </summary>
    Task<RefreshToken?> GetByStoredTokenHashAsync(StoredCredentialHash storedHash, CancellationToken cancellationToken);

    /// <summary>
    /// Updates a refresh token (for revocation or rotation).
    /// </summary>
    Task UpdateAsync(RefreshToken token, CancellationToken cancellationToken);

    /// <summary>
    /// Rotates a refresh token atomically: in ONE transaction, records the activity on
    /// the token's session — but only if the session is still live — persists the
    /// revocation already recorded on <paramref name="revokedOld"/> — but only if
    /// the stored row is still live — and creates <paramref name="replacement"/>.
    /// </summary>
    /// <remarks>
    /// The session's row is the judge (OI-114). It is written first, so an ending that
    /// commits before it leaves no row to change and nothing is rotated, and an ending
    /// that comes after it waits, then revokes the replacement it finds.
    /// <para>
    /// This is the refresh primitive's single write. Two requests that read the
    /// same live token race here, and exactly one of them wins: the revoking
    /// UPDATE is conditioned on <c>[RevokedAt] IS NULL</c>, so the second finds no
    /// row to change. The loser's transaction is rolled back and nothing it wrote
    /// survives. If creating the replacement fails, the revocation is rolled back
    /// with it and the old token stays live, so a retry is an ordinary rotation
    /// rather than reuse.
    /// </para>
    /// </remarks>
    /// <param name="revokedOld">The presented token, after <c>Revoke</c> recorded the rotation on it.</param>
    /// <param name="replacement">The token that takes its place, in the same session. The session's
    /// expiry slides to this token's.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<RefreshRotationOutcome> TryRotateAsync(RefreshToken revokedOld, RefreshToken replacement, CancellationToken cancellationToken);

    /// <summary>
    /// Stores one more token of a session, only while that session is live: the answer to a
    /// refresh that lost its rotation to another request of the same holder. The session is
    /// written first and in the same transaction, as in <see cref="TryRotateAsync"/>.
    /// </summary>
    /// <param name="sibling">The token to store.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>false</c> when the session has ended or has no row; nothing was written.</returns>
    Task<bool> TryCreateSiblingAsync(RefreshToken sibling, CancellationToken cancellationToken);

    /// <summary>
    /// Revokes all tokens for a user and ends their active sessions.
    /// </summary>
    /// <returns>
    /// <see cref="UserTokenRevocation.LiveTokenCount"/>: the number of tokens
    /// that were still LIVE when this ran - unrevoked and unexpired.
    /// Expired-but-unrevoked rows are swept up too, but are excluded from the
    /// count so that callers can tell whether the account owner actually lost
    /// anything. Zero means everything was already gone, which is what a
    /// repeated revocation of the same incident looks like.
    /// <see cref="UserTokenRevocation.Sessions"/>: the sessions it ended, so
    /// that their applications can be told (OI-155 PR B2, D-B2-4 (a)).
    /// </returns>
    Task<UserTokenRevocation> RevokeAllForUserAsync(Guid userId, Guid? revokedBy, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="RevokeAllForUserAsync"/>, and the single sign-on of the person's browsers in the same
    /// transaction (OI-114): "sign out everywhere", and every act that takes the whole account back.
    /// </summary>
    /// <param name="userId">The person.</param>
    /// <param name="exceptIdpSession">The fingerprints of the one browser session that stays, or null to end every one.</param>
    /// <param name="revokedBy">Actor recorded on the revoked tokens.</param>
    /// <param name="reason">Reason recorded on the ended sessions and the revoked tokens.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>As <see cref="RevokeAllForUserAsync"/>.</returns>
    Task<UserTokenRevocation> RevokeAllWithBrowsersAsync(
        Guid userId,
        CredentialHashCandidates? exceptIdpSession,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken);

    /// <summary>
    /// Revokes all tokens for a user on a specific device.
    /// </summary>
    Task RevokeByDeviceAsync(Guid userId, string deviceInfo, Guid? revokedBy, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Revokes all active tokens belonging to a login session.
    /// </summary>
    Task RevokeBySessionIdAsync(Guid sessionId, Guid? revokedBy, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Revokes every live token scoped to one application, leaving tokens for
    /// other applications and for the platform alone. Used when the application
    /// is switched off, deleted, or stops being open to everyone.
    /// </summary>
    /// <returns>
    /// The distinct session ids of the tokens THIS call revoked. A live token
    /// names its session even when the session row was already ended by the
    /// expiry sweep or was never written, so these are the sessions whose access
    /// tokens may still be out.
    /// </returns>
    Task<IReadOnlyList<Guid>> RevokeAllForApplicationAsync(Guid applicationId, Guid? revokedBy, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Revokes one user's live tokens for one application. Used when an
    /// invitation is withdrawn: the user loses that application and keeps
    /// everything else.
    /// </summary>
    /// <returns>The distinct session ids of the tokens THIS call revoked.</returns>
    Task<IReadOnlyList<Guid>> RevokeForUserAndApplicationAsync(Guid userId, Guid applicationId, Guid? revokedBy, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// True when the session still holds a refresh token that is neither revoked
    /// nor expired: the family is alive, whatever its session row says.
    /// </summary>
    /// <remarks>
    /// Asked of the tokens alone: an ending commits the session's row first and revokes its
    /// tokens after, so a live token under an ended row is one that ending has not reached yet.
    /// It cannot be renewed (<see cref="TryRotateAsync"/>).
    /// </remarks>
    Task<bool> HasLiveTokenInSessionAsync(Guid sessionId, CancellationToken cancellationToken);

    /// <summary>
    /// Moves the user's live tokens linked to one IdP session onto another: the
    /// person signed in again in the same browser, so the chains born from the
    /// session being replaced now count as the new one's use (OI-154).
    /// </summary>
    /// <returns>The number of tokens moved.</returns>
    Task<int> RelinkIdpSessionAsync(
        Guid userId, Guid fromIdpSessionId, Guid toIdpSessionId, CancellationToken cancellationToken);

    /// <summary>
    /// Moves the user's live APPLICATION tokens (an application id set) linked to one IdP session
    /// onto another, whatever the first session's state (OI-155): an application's chain does not
    /// end with a session that went idle, so the same person signing in again in that browser
    /// takes it along, and a later sign-out there still reaches it. A platform app's own tokens are
    /// left where they are.
    /// </summary>
    /// <returns>The number of tokens moved.</returns>
    Task<int> RelinkApplicationChainsAsync(
        Guid userId, Guid fromIdpSessionId, Guid toIdpSessionId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the user's unrevoked tokens born from one IdP session (single logout, OI-155): every
    /// chain, an application's or a platform app's, that an explicit end of that session must end.
    /// Expired tokens are included: their session's access token may still be in use.
    /// </summary>
    Task<IReadOnlyList<RefreshToken>> GetLiveByIdpSessionAsync(
        Guid userId, Guid idpSessionId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets all active tokens for a user.
    /// </summary>
    Task<IReadOnlyList<RefreshToken>> GetActiveTokensForUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes at most <paramref name="batchSize"/> rows that fell out of use
    /// before <paramref name="olderThanUtc"/>, and reports how many went.
    /// </summary>
    /// <remarks>
    /// One bounded batch per call, deliberately. The caller loops, which keeps
    /// the row count of a single statement below the ~5000 locks at which SQL
    /// Server escalates to a table lock, and keeps each batch in its own implicit
    /// transaction so the log can be truncated between them. An unbounded DELETE
    /// over a table that accumulated for months would hold both.
    /// <para>
    /// The cutoff is passed in rather than computed here so every table is swept
    /// against one clock — the application's — instead of each statement reading
    /// the database server's.
    /// </para>
    /// </remarks>
    /// <returns>Rows deleted; a value below <paramref name="batchSize"/> means the table is drained.</returns>
    Task<int> CleanupExpiredAsync(DateTime olderThanUtc, int batchSize, CancellationToken cancellationToken);
}
