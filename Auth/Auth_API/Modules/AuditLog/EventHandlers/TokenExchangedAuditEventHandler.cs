using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when an application's server acted for a signed-in person in
/// another application (OI-293, OAuth token exchange): the first exchange of each of the person's
/// sessions in the acting application into each target (<see cref="TokenExchangeAuditRecord"/>),
/// filed under the person, the target and the session, naming the acting application.
/// </summary>
/// <remarks>
/// Best-effort, like every audit handler here until the durable publisher exists: the token is
/// already issued, so a failure is logged and never propagated, and the pair is forgotten so the
/// next exchange writes the row. The details are serialized, not interpolated.
/// </remarks>
public class TokenExchangedAuditEventHandler : INotificationHandler<TokenExchangedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly TokenExchangeAuditRecord _record;
    private readonly ILogger<TokenExchangedAuditEventHandler> _logger;

    public TokenExchangedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        TokenExchangeAuditRecord record,
        ILogger<TokenExchangedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _record = record;
        _logger = logger;
    }

    public async Task Handle(TokenExchangedEvent notification, CancellationToken cancellationToken)
    {
        if (!_record.ShouldAudit(notification.SessionId, notification.TargetApplicationId))
        {
            return;
        }

        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Authentication,
                action: AuditActions.TokenExchanged,
                userId: notification.UserId,
                performedBy: notification.UserId,
                applicationId: notification.TargetApplicationId,
                entityType: "Application",
                entityId: notification.TargetApplicationId,
                ipAddress: notification.IpAddress,
                additionalData: JsonSerializer.Serialize(new
                {
                    applicationCode = notification.TargetApplicationCode,
                    actorApplicationId = notification.ActorApplicationId,
                    actorApplicationCode = notification.ActorApplicationCode
                }),
                sessionId: notification.SessionId);

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug(
                "Audit log created for TokenExchangedEvent {EventId}: application {TargetApplicationId}, actor {ActorApplicationId}",
                notification.EventId, notification.TargetApplicationId, notification.ActorApplicationId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _record.Forget(notification.SessionId, notification.TargetApplicationId);
            _logger.LogError(ex,
                "Failed to write the audit row for TokenExchangedEvent {EventId}: application {TargetApplicationId}, actor {ActorApplicationId}",
                notification.EventId, notification.TargetApplicationId, notification.ActorApplicationId);
        }
    }
}
