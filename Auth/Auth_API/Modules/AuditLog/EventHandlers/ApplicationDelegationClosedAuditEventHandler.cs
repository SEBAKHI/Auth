using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when an application was closed to an actor application (OI-293,
/// OAuth token exchange), naming the target, the actor and the administrator.
/// </summary>
/// <remarks>
/// Best-effort, like its sibling for the opening (<see cref="ApplicationDelegationOpenedAuditEventHandler"/>):
/// the pair is already removed, so a failure is logged and never propagated.
/// </remarks>
public class ApplicationDelegationClosedAuditEventHandler : INotificationHandler<ApplicationDelegationClosedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<ApplicationDelegationClosedAuditEventHandler> _logger;

    public ApplicationDelegationClosedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<ApplicationDelegationClosedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(ApplicationDelegationClosedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Application,
                action: AuditActions.ApplicationDelegationClosed,
                performedBy: notification.TriggeredBy,
                applicationId: notification.TargetApplicationId,
                entityType: "Application",
                entityId: notification.TargetApplicationId,
                additionalData: JsonSerializer.Serialize(new
                {
                    applicationCode = notification.TargetApplicationCode,
                    actorApplicationId = notification.ActorApplicationId,
                    actorApplicationCode = notification.ActorApplicationCode
                }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug(
                "Audit log created for ApplicationDelegationClosedEvent {EventId}: application {TargetApplicationId}, actor {ActorApplicationId}",
                notification.EventId, notification.TargetApplicationId, notification.ActorApplicationId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Failed to write the audit row for ApplicationDelegationClosedEvent {EventId}: application {TargetApplicationId}, actor {ActorApplicationId}",
                notification.EventId, notification.TargetApplicationId, notification.ActorApplicationId);
        }
    }
}
