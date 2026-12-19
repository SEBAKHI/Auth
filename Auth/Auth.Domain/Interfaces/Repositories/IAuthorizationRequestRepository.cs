using Auth.Domain.Entities;
using Auth.Domain.ValueObjects;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// Repository interface for pending OAuth authorize requests (OI-145).
/// </summary>
public interface IAuthorizationRequestRepository
{
    /// <summary>
    /// Stores a new pending request where its source still has room (OI-326 PR E, R1), first removing a
    /// few expired ones: one statement counts the live pending requests of the source's partition, and of
    /// its /48 when it has one, and stores the request only under both ceilings.
    /// </summary>
    /// <remarks>
    /// Every authorize without a session writes a row, so creation is bounded per network here and not
    /// in total; removing more expired rows than it adds keeps the table near the requests that can still
    /// resume, whatever the daily sweep's per-run ceiling. A completed request counts on its person
    /// instead (<see cref="CompleteAsync"/>). Two requests that count at the same moment may both pass a
    /// partition with one place left: a few rows over, which the gateway's general bucket bounds.
    /// </remarks>
    /// <returns>Null when the request was stored; otherwise why not, and until when.</returns>
    Task<PendingRequestRefusal?> TryCreateAsync(
        AuthorizationRequest request, PendingRequestCeiling ceiling, CancellationToken cancellationToken);

    /// <summary>
    /// Counts a pending request on the person whose sign-in completed it, from then on, while that person
    /// holds fewer than <paramref name="ceiling"/> live completed requests (OI-326 PR E, R1): the request then
    /// leaves its source's keys. Otherwise it stays on its source. A request completed once keeps its first
    /// person.
    /// </summary>
    /// <remarks>
    /// Never refuses: the code is already issued, so a full person leaves the request counting on its source,
    /// the stricter of the two. A database failure, opening the connection included, leaves it there too, and
    /// the sign-in goes on; any other exception, cancellation included, reaches the caller.
    /// </remarks>
    Task CompleteAsync(Guid id, Guid userId, int ceiling, DateTime nowUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the request whose handle is stored under one of the candidates, or null when there is none
    /// or it expired at or before <paramref name="nowUtc"/>.
    /// </summary>
    /// <remarks>
    /// The instant is passed in rather than read from the database server, so
    /// a resume and the sweep judge expiry against the same clock, the
    /// application's.
    /// </remarks>
    Task<AuthorizationRequest?> GetLiveByHandleHashAsync(
        CredentialHashCandidates candidates, DateTime nowUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Persists <see cref="AuthorizationRequest.DropOrganizationRequest"/>: the
    /// request no longer asks for an organization.
    /// </summary>
    Task ClearCreateOrganizationAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes at most <paramref name="batchSize"/> requests that expired before
    /// <paramref name="olderThanUtc"/>, and reports how many went.
    /// </summary>
    /// <remarks>
    /// One bounded batch per call; the caller loops (see
    /// <see cref="IAuthorizationCodeRepository.CleanupExpiredAsync"/>).
    /// </remarks>
    /// <returns>Rows deleted; a value below <paramref name="batchSize"/> means the table is drained.</returns>
    Task<int> CleanupExpiredAsync(DateTime olderThanUtc, int batchSize, CancellationToken cancellationToken);
}

/// <summary>
/// Where a new pending request counts (OI-326 PR E, R1), and how many live pending requests each of its two
/// layers may hold.
/// </summary>
/// <param name="SourceKey">The source's partition: the network, after the class a request counted apart is in.</param>
/// <param name="SourceWideKey">The same for the network's IPv6 /48; null for IPv4.</param>
/// <param name="Ceiling">The live pending requests one partition may hold.</param>
/// <param name="WideCeiling">The live pending requests one /48 partition may hold.</param>
public sealed record PendingRequestCeiling(string SourceKey, string? SourceWideKey, int Ceiling, int WideCeiling);

/// <summary>A pending request refused for its source's ceiling (OI-326 PR E, R1).</summary>
/// <param name="RetryAtUtc">
/// When the full layer frees a place: the expiry of its C-th newest live pending request, C being its ceiling,
/// which is its oldest when it holds exactly C; the moment of the refusal when a place was already free again
/// by the time it was read.
/// </param>
/// <param name="OnWideLayer">Whether the /48 was full and the network was not.</param>
public sealed record PendingRequestRefusal(DateTime RetryAtUtc, bool OnWideLayer);
