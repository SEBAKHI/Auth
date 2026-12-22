using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Records a change of an organization member's membership role, with the role before and after.
/// </summary>
/// <remarks>Best-effort: the change has committed, and a failure here is logged, never rethrown.</remarks>
public class OrganizationMemberRoleChangedAuditEventHandler : INotificationHandler<OrganizationMemberRoleChangedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<OrganizationMemberRoleChangedAuditEventHandler> _logger;

    public OrganizationMemberRoleChangedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<OrganizationMemberRoleChangedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(OrganizationMemberRoleChangedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Authorization,
                action: AuditActions.OrganizationMemberRoleChanged,
                userId: notification.UserId,
                performedBy: notification.ChangedBy,
                entityType: "OrganizationUser",
                entityId: notification.UserId,
                oldValues: JsonSerializer.Serialize(new { roleId = notification.OldRoleId, roleName = notification.OldRoleName }),
                newValues: JsonSerializer.Serialize(new { roleId = notification.NewRoleId, roleName = notification.NewRoleName }),
                additionalData: JsonSerializer.Serialize(new { organizationId = notification.OrganizationId }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug("Audit log created for OrganizationMemberRoleChangedEvent: {UserId}", notification.UserId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to write the audit row for OrganizationMemberRoleChangedEvent: {UserId}", notification.UserId);
        }
    }
}
