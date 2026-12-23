using Auth.Domain.Entities;
using Auth.Domain.ValueObjects;
using ErrorOr;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// How close a user is to their concurrent-session limit.
/// </summary>
/// <param name="Count">Live sessions: not ended and not expired.</param>
/// <param name="EarliestExpiry">
/// When the first of those sessions expires, and therefore the soonest a slot
/// can free itself without the user acting. Null only when there are none.
/// A session extended by activity moves later, so this is the earliest a slot
/// may open, never a promise of when it will.
/// </param>
public readonly record struct ActiveSessionPressure(int Count, DateTime? EarliestExpiry);

/// <summary>
/// Repository interface for user session operations.
/// </summary>
/// <remarks>
/// Every ending of one person's sessions waits for that person's lock, ends the rows in one statement
/// and returns the rows THAT statement ended (OI-114). From its commit on, no refresh of those sessions
/// is answered (<see cref="IRefreshTokenRepository.TryRotateAsync"/>).
/// </remarks>
public interface IUserSessionRepository
{
    /// <summary>
    /// Gets a session by its ID.
    /// </summary>
    Task<UserSession?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// The session's last proof with no new sign-in, or null when it made none. Read apart from
    /// the session, and only once its own sign-in is too old to count, so an API that reaches a
    /// database without these columns fails only on the change it was asked for, never on a
    /// sign-in.
    /// </summary>
    Task<SessionProof?> GetLastProofAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Gets a session by its token hash.
    /// </summary>
    Task<UserSession?> GetByTokenHashAsync(string tokenHash, CancellationToken cancellationToken);

    /// <summary>
    /// Writes a sign-in's session and its first refresh token, in one transaction under the owner's lock
    /// (OI-114): both or neither, so a session is never without its token nor a token without its session.
    /// </summary>
    /// <remarks>
    /// The account is looked at again first, under the same lock its password is replaced under
    /// (<see cref="IUserRepository.ChangePasswordAsync"/> and the two beside it). A sign-in that proved a
    /// password replaced since therefore writes nothing, and one that wrote its session before the
    /// replacement is ended by it.
    /// </remarks>
    /// <param name="session">The session to start.</param>
    /// <param name="firstToken">Its first refresh token, naming that session.</param>
    /// <param name="premise">What the sign-in took for true about the account when its proof was accepted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success, or <see cref="SignInPremise.Judge"/>'s refusal, with nothing written.</returns>
    Task<ErrorOr<Success>> CreateWithFirstTokenAsync(
        UserSession session,
        RefreshToken firstToken,
        SignInPremise premise,
        CancellationToken cancellationToken);

    /// <summary>
    /// What a refresh writes to its session row: the activity time, and the expiry
    /// slid forward to <paramref name="expiresAt"/>, the expiry of the refresh token
    /// the refresh hands out, so the row lives as long as its refresh chain.
    /// </summary>
    /// <remarks>
    /// One guarded statement, and the condition of the refresh (OI-114). It touches only a
    /// row of <paramref name="userId"/> that is not ended, so it never revives a session a
    /// sign-out ended after the refresh read it; and it never moves the expiry backwards, so
    /// a refresh racing another, or one with rotation off, cannot shorten it. It never writes
    /// the row's end. Called on its own only while rotation is off: a rotation writes the same
    /// statement inside its transaction
    /// (<see cref="IRefreshTokenRepository.TryRotateAsync"/>).
    /// </remarks>
    /// <param name="sessionId">The session the refreshed token belongs to.</param>
    /// <param name="userId">The token's owner; a row of anyone else is left alone.</param>
    /// <param name="now">The activity time to record (UTC).</param>
    /// <param name="expiresAt">The expiry of the refresh token handed out (UTC).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>false</c> when the session has ended or has no row: the refresh is refused.</returns>
    Task<bool> TouchOnRefreshAsync(
        Guid sessionId,
        Guid userId,
        DateTime now,
        DateTime expiresAt,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets all active sessions for a user. <paramref name="sortBy"/> accepts the
    /// allow-listed field names in <see cref="Constants.SortFields.Sessions"/>;
    /// null keeps the default order.
    /// </summary>
    Task<IReadOnlyList<UserSession>> GetActiveSessionsForUserAsync(
        Guid userId,
        string? sortBy,
        Enums.SortDirection sortDirection,
        CancellationToken cancellationToken);

    /// <summary>
    /// Counts the user's live sessions and reports when the first of them frees
    /// its slot, using the same "active" definition as
    /// <see cref="GetActiveSessionsForUserAsync"/>: not ended and not expired.
    /// </summary>
    /// <remarks>
    /// Both values come from one pass so they cannot disagree: asked separately,
    /// a session expiring between the two queries would produce a count that no
    /// longer matches the expiry reported beside it, and the refusal message
    /// quotes both numbers to the person it is turning away.
    /// </remarks>
    Task<ActiveSessionPressure> GetActiveSessionPressureAsync(
        Guid userId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Ends every active session the user has beyond <paramref name="keepNewest"/>,
    /// keeping the most recently used ones, and returns the sessions it ended.
    ///
    /// Ordered by last activity rather than start time on purpose: the session
    /// started first may be the phone its owner picks up hourly, while the one
    /// nobody has touched in a week is the forgotten machine. Activity is what
    /// identifies the session a user will not miss.
    ///
    /// Convergent by design — it ends everything past the limit, not one row —
    /// so a lowered limit or a transient failure is corrected by the next
    /// sign-in rather than leaving the account permanently over its cap.
    /// </summary>
    /// <param name="userId">The user whose sessions to trim.</param>
    /// <param name="keepNewest">How many of the most recently used sessions survive.</param>
    /// <param name="reason">Reason recorded on each ended session.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The sessions this call ended; empty when the user was within the limit.</returns>
    Task<IReadOnlyList<UserSession>> TerminateBeyondLimitAsync(
        Guid userId,
        int keepNewest,
        string reason,
        CancellationToken cancellationToken);

    /// <summary>
    /// Terminates all sessions for a user.
    /// </summary>
    /// <returns>The sessions THIS call ended.</returns>
    Task<IReadOnlyList<UserSession>> TerminateAllForUserAsync(Guid userId, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Terminates all sessions for a user except the specified one.
    /// </summary>
    /// <returns>The sessions THIS call ended.</returns>
    Task<IReadOnlyList<UserSession>> TerminateOtherSessionsAsync(Guid userId, Guid exceptSessionId, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Ends the person's sessions and the single sign-on of their browsers in one transaction, under the owner's
    /// lock, except what <paramref name="ending"/> leaves (OI-114): no browser is still signed in once its
    /// sessions have ended, and none has lost its single sign-on when they have not.
    /// </summary>
    /// <returns>The sessions THIS call ended.</returns>
    Task<IReadOnlyList<UserSession>> TerminateWithBrowsersAsync(Guid userId, SessionEnding ending, CancellationToken cancellationToken);

    /// <summary>
    /// Ends every session one browser of the person started and then its single sign-on, in one transaction, under
    /// the owner's lock (OI-114): a browser that is forgotten opens no application without a sign-in, and one that
    /// could not be forgotten has lost nothing. The person's other browsers keep theirs.
    /// </summary>
    /// <param name="userId">The person.</param>
    /// <param name="deviceHash">Signature of the browser.</param>
    /// <param name="currentSessionId">The session of whoever asks: the single sign-on it came from stays, also when
    /// one browser is known under two signatures, one of them the forgotten one. Null spares none.</param>
    /// <param name="reason">The reason recorded on each ended row.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The sessions THIS call ended.</returns>
    Task<IReadOnlyList<UserSession>> TerminateBrowserAsync(
        Guid userId, string deviceHash, Guid? currentSessionId, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Terminates a specific session of <paramref name="userId"/>; a session of anyone else is left alone.
    /// </summary>
    /// <returns>Whether THIS call ended it: false when it had already ended, or is not that person's.</returns>
    Task<bool> TerminateAsync(Guid sessionId, Guid userId, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Terminates every active session belonging to one application. Only the
    /// OAuth token endpoint stamps <c>UserSession.ApplicationId</c>, so platform
    /// sessions (null) are untouched.
    /// </summary>
    /// <returns>
    /// The ids of the sessions THIS call ended, for the caller to blacklist; a
    /// session another call ended first is not among them.
    /// </returns>
    Task<IReadOnlyList<Guid>> TerminateForApplicationAsync(Guid applicationId, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Terminates one user's active sessions for one application.
    /// </summary>
    /// <returns>The ids of the sessions THIS call ended, for the caller to blacklist.</returns>
    Task<IReadOnlyList<Guid>> TerminateForUserAndApplicationAsync(Guid userId, Guid applicationId, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Stamps sessions that have passed their expiry as ended, at most
    /// <paramref name="batchSize"/> per call, and reports how many were stamped.
    /// </summary>
    /// <remarks>
    /// This one does NOT delete, which is why it is not called CleanupExpired:
    /// a session row is history a user can see, so the sweep corrects its
    /// EndReason instead of erasing it. Untouched rows were already invisible
    /// to every active-session query, so this changes what the history SAYS,
    /// never who is signed in.
    /// </remarks>
    /// <returns>Rows stamped; below <paramref name="batchSize"/> means none are left.</returns>
    Task<int> MarkExpiredSessionsEndedAsync(int batchSize, CancellationToken cancellationToken);
}
