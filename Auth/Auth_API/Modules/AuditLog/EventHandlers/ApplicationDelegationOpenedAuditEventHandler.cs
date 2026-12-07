using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when an application was opened to an actor application (OI-293,
/// OAuth token exchange), naming the target, the actor, the rate limit it opened with (OI-309)
/// and the administrator.
/// </summary>
/// <remarks>
/// Best-effort, like every audit handler here until the durable publisher exists: the pair is
/// already stored, so a failure is logged and never propagated. The details are serialized, not
/// interpolated.
/// </remarks>
public class ApplicationDelegationOpenedAuditEventHandler : INotificationHandler<ApplicationDelegationOpenedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<ApplicationDelegationOpenedAuditEventHandler> _logger;

    public ApplicationDelegationOpenedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<ApplicationDelegationOpenedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(ApplicationDelegationOpenedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Application,
                action: AuditActions.ApplicationDelegationOpened,
                performedBy: notification.TriggeredBy,
                applicationId: notification.TargetApplicationId,
                entityType: "Application",
                entityId: notification.TargetApplicationId,
                // The rate limit the pair opened with, shown in the audit log's detail.
                newValues: JsonSerializer.Serialize(new { requestsPerMinutePerPerson = notification.RequestsPerMinutePerPerson }),
                additionalData: JsonSerializer.Serialize(new
                {
                    applicationCode = notification.TargetApplicationCode,
                    actorApplicationId = notification.ActorApplicationId,
                    actorApplicationCode = notification.ActorApplicationCode,
                    requestsPerMinutePerPerson = notification.RequestsPerMinutePerPerson
                }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug(
                "Audit log created for ApplicationDelegationOpenedEvent {EventId}: application {TargetApplicationId}, actor {ActorApplicationId}",
                notification.EventId, notification.TargetApplicationId, notification.ActorApplicationId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Failed to write the audit row for ApplicationDelegationOpenedEvent {EventId}: application {TargetApplicationId}, actor {ActorApplicationId}",
                notification.EventId, notification.TargetApplicationId, notification.ActorApplicationId);
        }
    }
}
