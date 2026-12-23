using MediatR;

namespace Auth.Application.Features.Secrets.Common;

/// <summary>
/// The one rule for the audit of a secret write (review of #234, P10). Every handler that writes a secret publishes
/// its audit event through it, after the write.
/// </summary>
/// <remarks>
/// <para>
/// The event goes out with a token that cannot be cancelled, so a caller that leaves the moment the secret is written
/// does not take the record of that change with it.
/// </para>
/// <para>
/// A failure to record it is logged at Error, naming what changed and who changed it, and never turns the write into
/// an error. The audit handler writes that line itself; the one here is for a failure before any handler ran, such as
/// a handler that could not be built. By then the secrets file holds the new value: an error would tell the administrator the opposite of what
/// happened, and a value shown only once (a generated gateway token or edge secret) would be lost with the answer.
/// The log line, which reaches the durable log file even when no database row can be written, is then the record.
/// </para>
/// </remarks>
public static class SecretWriteAudit
{
    /// <summary>Publishes <paramref name="auditEvent"/> for a write that already happened; never throws.</summary>
    /// <param name="publisher">The publisher the handler holds.</param>
    /// <param name="auditEvent">The audit event of the write.</param>
    /// <param name="logger">The handler's logger, which receives the failure.</param>
    /// <param name="changed">What was written, as the log line names it: a secret's key or an operation's name.</param>
    /// <param name="changedBy">The administrator who wrote it.</param>
    public static async Task PublishSecretWriteAuditAsync<TEvent>(
        this IPublisher publisher,
        TEvent auditEvent,
        ILogger logger,
        string changed,
        Guid changedBy)
        where TEvent : INotification
    {
        try
        {
            await publisher.Publish(auditEvent, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "{Changed} was written by user {UserId}, but its audit row could not be written. The write stands; " +
                "this log line is the record of that change.",
                changed,
                changedBy);
        }
    }
}
