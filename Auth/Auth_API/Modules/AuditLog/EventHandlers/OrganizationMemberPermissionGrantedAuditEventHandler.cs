using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Records an application's permission given to an organization's member directly.
/// </summary>
/// <remarks>Best-effort: the change has committed, and a failure here is logged, never rethrown.</remarks>
public class OrganizationMemberPermissionGrantedAuditEventHandler : INotificationHandler<OrganizationMemberPermissionGrantedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<OrganizationMemberPermissionGrantedAuditEventHandler> _logger;

    public OrganizationMemberPermissionGrantedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<OrganizationMemberPermissionGrantedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(OrganizationMemberPermissionGrantedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Authorization,
                action: AuditActions.OrganizationMemberPermissionGranted,
                userId: notification.UserId,
                performedBy: notification.GrantedBy,
                entityType: "OrganizationUser",
                entityId: notification.UserId,
                applicationId: notification.ApplicationId,
                additionalData: JsonSerializer.Serialize(new
                {
                    organizationId = notification.OrganizationId,
                    permissionId = notification.PermissionId,
                    permissionCode = notification.PermissionCode,
                    expiresAt = notification.ExpiresAt
                }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug("Audit log created for OrganizationMemberPermissionGrantedEvent: {UserId}", notification.UserId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to write the audit row for OrganizationMemberPermissionGrantedEvent: {UserId}", notification.UserId);
        }
    }
}
