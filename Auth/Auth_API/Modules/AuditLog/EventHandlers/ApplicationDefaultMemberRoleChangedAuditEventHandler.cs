using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when an application's default role for new members is set,
/// replaced or cleared (OI-293 P3). Every person entering the application while it is open to
/// everyone receives that role once, so the setting gets its own line rather than being buried
/// in a settings diff.
/// </summary>
/// <remarks>
/// Best-effort, like its sibling for the two-step requirement: the save has already committed,
/// so a failure here is logged and never propagated. No user is the subject: the row names the
/// application and the administrator, and the role before and after.
/// </remarks>
public class ApplicationDefaultMemberRoleChangedAuditEventHandler
    : INotificationHandler<ApplicationDefaultMemberRoleChangedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<ApplicationDefaultMemberRoleChangedAuditEventHandler> _logger;

    public ApplicationDefaultMemberRoleChangedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<ApplicationDefaultMemberRoleChangedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(ApplicationDefaultMemberRoleChangedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Application,
                action: AuditActions.ApplicationDefaultMemberRoleChanged,
                performedBy: notification.TriggeredBy,
                applicationId: notification.ApplicationId,
                entityType: "Application",
                entityId: notification.ApplicationId,
                additionalData: JsonSerializer.Serialize(new
                {
                    applicationCode = notification.ApplicationCode,
                    previousDefaultMemberRoleId = notification.PreviousRoleId,
                    defaultMemberRoleId = notification.RoleId
                }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug(
                "Audit log created for ApplicationDefaultMemberRoleChangedEvent {EventId}: application {ApplicationId}, role {RoleId}",
                notification.EventId, notification.ApplicationId, notification.RoleId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Failed to write the audit row for ApplicationDefaultMemberRoleChangedEvent {EventId}: application {ApplicationId}",
                notification.EventId, notification.ApplicationId);
        }
    }
}
