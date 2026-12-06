using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when a person agreed, on the consent page, that an application which
/// acts for its users in other applications may act for them (OI-293 P5): filed under the person
/// and the application, naming the program address they agreed for.
/// </summary>
/// <remarks>
/// Best-effort, like every audit handler here until the durable publisher exists: the agreement is
/// already stored, so a failure is logged and never propagated. The details are serialized, not
/// interpolated.
/// </remarks>
public class DelegationConsentGrantedAuditEventHandler : INotificationHandler<DelegationConsentGrantedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<DelegationConsentGrantedAuditEventHandler> _logger;

    public DelegationConsentGrantedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<DelegationConsentGrantedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(DelegationConsentGrantedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Authentication,
                action: AuditActions.DelegationConsentGranted,
                userId: notification.UserId,
                performedBy: notification.UserId,
                applicationId: notification.ApplicationId,
                entityType: "Application",
                entityId: notification.ApplicationId,
                ipAddress: notification.IpAddress,
                additionalData: JsonSerializer.Serialize(new
                {
                    applicationCode = notification.ApplicationCode,
                    redirectOrigin = notification.RedirectOrigin
                }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug(
                "Audit log created for DelegationConsentGrantedEvent {EventId}: application {ApplicationId}",
                notification.EventId, notification.ApplicationId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Failed to write the audit row for DelegationConsentGrantedEvent {EventId}: application {ApplicationId}",
                notification.EventId, notification.ApplicationId);
        }
    }
}
