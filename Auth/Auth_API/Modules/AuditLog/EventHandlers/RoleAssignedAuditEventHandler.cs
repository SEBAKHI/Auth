using System.Text.Json;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Events;
using Auth.Domain.Constants;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when a role is assigned to a user.
/// </summary>
public class RoleAssignedAuditEventHandler : INotificationHandler<RoleAssignedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<RoleAssignedAuditEventHandler> _logger;

    public RoleAssignedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<RoleAssignedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(RoleAssignedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            // Serialized, never interpolated: a role name is free text, and one holding
            // a quote or a backslash wrote malformed JSON into the audit row.
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Authorization,
                action: AuditActions.RoleAssigned,
                userId: notification.UserId,
                performedBy: notification.AssignedBy,
                applicationId: notification.ApplicationId,
                entityType: "UserRole",
                entityId: notification.UserId,
                additionalData: JsonSerializer.Serialize(new { roleId = notification.RoleId, roleName = notification.RoleName }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug("Audit log created for RoleAssignedEvent: User {UserId}, Role {RoleId}",
                notification.UserId, notification.RoleId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Best-effort: the change has committed, and a failure here must not skip the handler that tells the person.
            _logger.LogError(ex, "Failed to write the audit row for RoleAssignedEvent: {UserId}", notification.UserId);
        }
    }
}
