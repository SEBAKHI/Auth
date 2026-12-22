using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.ReadModels.Notifications;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// Repository interface for the notification outbox: enqueue, claim-based
/// dispatch (safe under concurrent pollers and crashes), and status updates.
/// </summary>
public interface INotificationOutboxRepository
{
    /// <summary>
    /// Inserts a pending message.
    /// </summary>
    Task EnqueueAsync(NotificationOutboxMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically claims up to <paramref name="batchSize"/> due Pending/Retry
    /// messages (marks them Processing) and returns them. Uses READPAST
    /// semantics so concurrent claimers never block or double-claim.
    /// </summary>
    Task<IReadOnlyList<NotificationOutboxMessage>> ClaimBatchAsync(
        int batchSize,
        CancellationToken cancellationToken);

    /// <summary>
    /// Marks a claimed message as sent. When <paramref name="redactBody"/> is
    /// true the rendered bodies are replaced with a placeholder — used for
    /// types whose content carries live one-time secrets, so they never rest
    /// in the delivery log after the send that needed them. A subject that can
    /// hold one, by the template it was made from, is replaced too.
    /// </summary>
    Task MarkSentAsync(Guid id, bool redactBody, CancellationToken cancellationToken);

    /// <summary>
    /// Records a failed attempt: increments the attempt count and schedules the
    /// retry, or dead-letters the message once <paramref name="maxAttempts"/>
    /// is reached. When <paramref name="redactBody"/> is true, the attempt that
    /// dead-letters the message also replaces its rendered bodies with the
    /// placeholder, as a send does (the subject on the same condition): no retry
    /// will need the secret they carry.
    /// </summary>
    Task MarkFailedAsync(
        Guid id,
        string error,
        DateTime nextAttemptAt,
        int maxAttempts,
        bool redactBody,
        CancellationToken cancellationToken);

    /// <summary>
    /// Returns stale Processing rows (claimed before <paramref name="claimedBefore"/> —
    /// an app-pool recycle died mid-send) to Pending for immediate re-dispatch.
    /// Returns the number of reclaimed rows.
    /// </summary>
    Task<int> ReclaimStaleAsync(DateTime claimedBefore, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the finished rows older than the cutoff (retention sweep): Sent rows
    /// by when they were sent, and Dead rows (retries exhausted) by when they were
    /// written. Both hold rendered recipient PII and must not outlive the retention;
    /// a Dead row used to stay until the account was deleted. Pending, Processing and
    /// Retry rows are never touched, however old. A Dead row past the cutoff can no
    /// longer be re-sent.
    /// </summary>
    /// <param name="cutoffUtc">Sent rows sent, and Dead rows written, before this instant are deleted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of deleted rows.</returns>
    Task<int> DeleteFinishedOlderThanAsync(DateTime cutoffUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Whether any due Pending/Retry work exists (startup catch-up probe).
    /// </summary>
    Task<bool> HasDueWorkAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Whether a message of type <paramref name="notificationTypeCode"/> for the account
    /// <paramref name="recipientUserId"/> was written at or after <paramref name="sinceUtc"/>,
    /// in any status but Dead (S25, ARR-0801: the unusual-sign-in email's hour floor; an email
    /// that died at delivery never reached its owner and must not hold the next one). A seek
    /// on the newest rows only: the window is short and the read is bounded by its caller.
    /// </summary>
    /// <param name="notificationTypeCode">The type, as <c>NotificationTypeCodes</c> names it.</param>
    /// <param name="recipientUserId">The account the message was for.</param>
    /// <param name="sinceUtc">The start of the window (UTC), inclusive.</param>
    /// <param name="cancellationToken">The caller's deadline, passed to the connection and the command.</param>
    Task<bool> HasMessageSinceAsync(
        string notificationTypeCode,
        Guid recipientUserId,
        DateTime sinceUtc,
        CancellationToken cancellationToken);

    #region Admin delivery log

    /// <summary>
    /// Gets a paginated delivery-log page (without body columns), with optional
    /// status/channel filters and recipient/type/subject search. A subject that can
    /// hold a one-time secret is the placeholder, and is searched as such.
    /// </summary>
    Task<(IReadOnlyList<NotificationOutboxListItem> Messages, int TotalCount)> GetPagedAsync(
        int pageNumber,
        int pageSize,
        NotificationDeliveryStatus? status,
        NotificationChannelType? channel,
        string? searchTerm,
        string? sortBy,
        SortDirection sortDirection,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets one outbox message with its full rendered bodies, and with its subject as
    /// the delivery log shows it: the placeholder where it can hold a one-time secret.
    /// </summary>
    Task<NotificationOutboxMessage?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Gets delivery-log counts by status for the overview screen.
    /// </summary>
    Task<NotificationOutboxStats> GetStatsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Requeues a failed (Retry/Dead) message for immediate dispatch. Returns
    /// false when the message is not in a retryable status.
    /// </summary>
    Task<bool> RequeueAsync(Guid id, CancellationToken cancellationToken);

    #endregion
}
