using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry for each unusual platform sign-in under <c>Risk:Mode = Notify</c>
/// (S25, AD7): <c>user.sign-in-unusual</c>, the account as subject and as actor (the
/// account the sign-in proved). Written whether the hour floor held the email or not.
/// </summary>
/// <remarks>
/// <para>
/// The details are the signals, whether the email was held, the event id and the time,
/// serialized (ARR-1058), and nothing else: never the country, the network, the address,
/// the device or the email address (AD11, TS12). The details are exportable to the account
/// owner later (ARR-0852), so they hold nothing that is not already theirs to read.
/// </para>
/// <para>
/// Critical, as the hard lock's row is: this row is how an administrator learns that an
/// account was signed into unusually, and how a held email is seen at all. A failure to
/// write it is caught, never propagated (the sign-in is complete), and logged once at Error
/// with <see cref="UserHardLockedAuditEventHandler.AuditWriteFailedEventCode"/>, the only
/// record of the missing row.
/// </para>
/// </remarks>
public sealed class UnusualSignInDetectedAuditEventHandler : INotificationHandler<UnusualSignInDetectedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<UnusualSignInDetectedAuditEventHandler> _logger;

    public UnusualSignInDetectedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<UnusualSignInDetectedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(UnusualSignInDetectedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Security,
                action: AuditActions.UserSignInUnusual,
                userId: notification.UserId,
                performedBy: notification.TriggeredBy,
                entityType: "User",
                entityId: notification.UserId,
                additionalData: JsonSerializer.Serialize(new
                {
                    eventId = notification.EventId,
                    signals = notification.Signals.ToString(),
                    emailHeld = notification.EmailHeld,
                    occurredAt = notification.OccurredAt
                }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug("Audit log created for UnusualSignInDetectedEvent: {UserId}", notification.UserId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "{EventCode}: the audit row for UnusualSignInDetectedEvent {EventId} on account {UserId} was not written",
                UserHardLockedAuditEventHandler.AuditWriteFailedEventCode, notification.EventId, notification.UserId);
        }
    }
}
