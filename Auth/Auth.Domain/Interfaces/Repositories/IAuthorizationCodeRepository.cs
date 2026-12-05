using Auth.Domain.Entities;
using Auth.Domain.ValueObjects;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// Repository interface for OAuth authorization code operations.
/// </summary>
public interface IAuthorizationCodeRepository
{
    /// <summary>
    /// Creates a new authorization code.
    /// </summary>
    Task<AuthorizationCode> CreateAsync(AuthorizationCode code, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically marks the PUBLIC code with the given hash as consumed and returns it.
    /// Returns null when no unconsumed public code with that hash exists — the caller
    /// must then treat the code as invalid (and may check
    /// <see cref="GetByCodeHashAsync"/> to detect a reuse attempt). A code issued to a
    /// server-side redirect URI is never consumed here (OI-171): only
    /// <see cref="ConsumeForClientAsync"/>, after the application authenticated, may.
    /// </summary>
    Task<AuthorizationCode?> ConsumeByCodeHashAsync(CredentialHashCandidates candidates, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically marks the code with the given hash as consumed and returns it, when it was
    /// issued to <paramref name="applicationId"/>, public or server-side alike (OI-171). For a
    /// request that authenticated as that application. Returns null when no unconsumed code of
    /// that application has the hash: a code of another application is left as it is. The
    /// consumed code is marked as requiring client authentication, so a later unauthenticated
    /// replay of it revokes nothing.
    /// </summary>
    Task<AuthorizationCode?> ConsumeForClientAsync(CredentialHashCandidates candidates, Guid applicationId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets a code by any fingerprint it may be stored under, regardless of state (used for
    /// reuse-attempt detection after a failed consume).
    /// </summary>
    Task<AuthorizationCode?> GetByCodeHashAsync(CredentialHashCandidates candidates, CancellationToken cancellationToken);

    /// <summary>
    /// Records which session a successful exchange produced, so a later replay
    /// of the same code knows exactly what to revoke.
    /// </summary>
    /// <remarks>
    /// Nothing else in the schema links a code to what it minted, and RFC 6749
    /// 4.1.2 asks the server to revoke everything issued from a code the moment
    /// that code is presented a second time.
    /// </remarks>
    Task RecordIssuedSessionAsync(Guid codeId, Guid sessionId, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes every code of <paramref name="applicationId"/> not redeemed yet, and reports how
    /// many went.
    /// </summary>
    /// <remarks>
    /// For a change that the codes already issued must not outlive: a new resource address
    /// (OI-293). A code issued without <c>resource</c> just before the address was set would
    /// otherwise still redeem in its remaining life, since the exchange accepts an absent
    /// <c>resource</c>, and start a session that never named the address. Redeemed rows stay:
    /// they are what tells a replayed code from an unknown one. A deleted code is then refused
    /// like any unknown code.
    /// </remarks>
    /// <returns>Rows deleted.</returns>
    Task<int> DeleteUnredeemedForApplicationAsync(Guid applicationId, CancellationToken cancellationToken);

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
