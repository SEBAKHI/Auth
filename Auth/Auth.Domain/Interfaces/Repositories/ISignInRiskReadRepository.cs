using Auth.Domain.ReadModels.Authentication;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// The reads behind the comparison of a platform sign-in with the account's history (S25,
/// AD6). Read only: nothing here writes, locks or counts toward a lock.
/// </summary>
/// <remarks>
/// Both reads take the caller's deadline as their token and set no command timeout of their
/// own: the deadline is the one budget of the comparison, and a read that outlives it is
/// cancelled, never waited for.
/// </remarks>
public interface ISignInRiskReadRepository
{
    /// <summary>
    /// The latest activity of the account's sessions other than the one this sign-in created
    /// (refreshes move it): null when there is none. Read apart from the attempt rows, so the
    /// dormancy signal survives when that read is cancelled.
    /// </summary>
    Task<DateTime?> GetLatestOtherSessionActivityAsync(
        Guid userId,
        Guid excludedSessionId,
        CancellationToken cancellationToken);

    /// <summary>
    /// The account's attempt rows the comparison needs, in one round trip: first the count of
    /// the window's rows from the index alone; above the threshold nothing else is read. Then
    /// the refused passwords after the floor, and the addresses of the recent platform successes.
    /// </summary>
    Task<SignInAttemptEvidence> GetAttemptEvidenceAsync(
        SignInAttemptQuery query,
        CancellationToken cancellationToken);
}
