using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates one audit log entry when the panel of an application's sign-in pages, or the
/// platform's logo on those pages without it, changed: both values before and after.
/// </summary>
/// <remarks>
/// Best-effort, like <see cref="ApplicationLogoHeightChangedAuditEventHandler"/>: the save has
/// already committed, so a failure here is logged and never propagated.
/// </remarks>
public class ApplicationLoginPanelChangedAuditEventHandler : INotificationHandler<ApplicationLoginPanelChangedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<ApplicationLoginPanelChangedAuditEventHandler> _logger;

    public ApplicationLoginPanelChangedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<ApplicationLoginPanelChangedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(ApplicationLoginPanelChangedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Application,
                action: AuditActions.ApplicationLoginPanelChanged,
                performedBy: notification.TriggeredBy,
                applicationId: notification.ApplicationId,
                entityType: "Application",
                entityId: notification.ApplicationId,
                oldValues: JsonSerializer.Serialize(new
                {
                    loginPanelShown = notification.ShownBefore,
                    loginPlatformLogoShown = notification.PlatformLogoShownBefore
                }),
                newValues: JsonSerializer.Serialize(new
                {
                    loginPanelShown = notification.ShownAfter,
                    loginPlatformLogoShown = notification.PlatformLogoShownAfter
                }),
                additionalData: JsonSerializer.Serialize(new { applicationCode = notification.ApplicationCode }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug(
                "Audit log created for ApplicationLoginPanelChangedEvent {EventId}: application {ApplicationId}",
                notification.EventId, notification.ApplicationId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Failed to write the audit row for ApplicationLoginPanelChangedEvent {EventId}: application {ApplicationId}",
                notification.EventId, notification.ApplicationId);
        }
    }
}
