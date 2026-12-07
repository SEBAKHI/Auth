using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when the rate limit of an open delegation pair changed (OI-309),
/// naming the target, the actor, the limit before and after (null for no limit) and the
/// administrator.
/// </summary>
/// <remarks>
/// Best-effort, like every audit handler here until the durable publisher exists: the limit is
/// already stored, so a failure is logged and never propagated. The details are serialized, not
/// interpolated.
/// </remarks>
public class ApplicationDelegationRequestLimitChangedAuditEventHandler
    : INotificationHandler<ApplicationDelegationRequestLimitChangedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<ApplicationDelegationRequestLimitChangedAuditEventHandler> _logger;

    public ApplicationDelegationRequestLimitChangedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<ApplicationDelegationRequestLimitChangedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(ApplicationDelegationRequestLimitChangedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Application,
                action: AuditActions.ApplicationDelegationRequestLimitChanged,
                performedBy: notification.TriggeredBy,
                applicationId: notification.TargetApplicationId,
                entityType: "Application",
                entityId: notification.TargetApplicationId,
                // The audit log's detail shows these two; null is no limit.
                oldValues: JsonSerializer.Serialize(new { requestsPerMinutePerPerson = notification.RequestsPerMinutePerPersonBefore }),
                newValues: JsonSerializer.Serialize(new { requestsPerMinutePerPerson = notification.RequestsPerMinutePerPersonAfter }),
                additionalData: JsonSerializer.Serialize(new
                {
                    applicationCode = notification.TargetApplicationCode,
                    actorApplicationId = notification.ActorApplicationId,
                    actorApplicationCode = notification.ActorApplicationCode,
                    requestsPerMinutePerPersonBefore = notification.RequestsPerMinutePerPersonBefore,
                    requestsPerMinutePerPersonAfter = notification.RequestsPerMinutePerPersonAfter
                }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug(
                "Audit log created for ApplicationDelegationRequestLimitChangedEvent {EventId}: application {TargetApplicationId}, actor {ActorApplicationId}",
                notification.EventId, notification.TargetApplicationId, notification.ActorApplicationId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Failed to write the audit row for ApplicationDelegationRequestLimitChangedEvent {EventId}: application {TargetApplicationId}, actor {ActorApplicationId}",
                notification.EventId, notification.TargetApplicationId, notification.ActorApplicationId);
        }
    }
}
