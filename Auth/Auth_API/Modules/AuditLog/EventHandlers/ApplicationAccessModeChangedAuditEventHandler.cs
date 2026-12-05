using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when an update opens an application to everyone or restricts it
/// to invited people (OI-293 P3, review F1). Opening is what starts handing out the
/// application's default role for members, so the row names who opened or closed it, and when,
/// rather than leaving the change buried in a settings save.
/// </summary>
/// <remarks>
/// Best-effort, like its siblings for the two-step requirement and the default role: the save
/// has already committed, so a failure here is logged and never propagated. No user is the
/// subject: the row names the application and the administrator, and the mode before and after
/// by name.
/// </remarks>
public class ApplicationAccessModeChangedAuditEventHandler
    : INotificationHandler<ApplicationAccessModeChangedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<ApplicationAccessModeChangedAuditEventHandler> _logger;

    public ApplicationAccessModeChangedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<ApplicationAccessModeChangedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(ApplicationAccessModeChangedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Application,
                action: AuditActions.ApplicationAccessModeChanged,
                performedBy: notification.TriggeredBy,
                applicationId: notification.ApplicationId,
                entityType: "Application",
                entityId: notification.ApplicationId,
                additionalData: JsonSerializer.Serialize(new
                {
                    applicationCode = notification.ApplicationCode,
                    previousAccessMode = notification.PreviousAccessMode.ToString(),
                    accessMode = notification.AccessMode.ToString()
                }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug(
                "Audit log created for ApplicationAccessModeChangedEvent {EventId}: application {ApplicationId}, AccessMode {AccessMode}",
                notification.EventId, notification.ApplicationId, notification.AccessMode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Failed to write the audit row for ApplicationAccessModeChangedEvent {EventId}: application {ApplicationId}",
                notification.EventId, notification.ApplicationId);
        }
    }
}
