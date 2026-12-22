using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Records the deletion of an organization, under its owner, with the name it had.
/// </summary>
/// <remarks>Best-effort: the change has committed, and a failure here is logged, never rethrown.</remarks>
public class OrganizationDeletedAuditEventHandler : INotificationHandler<OrganizationDeletedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<OrganizationDeletedAuditEventHandler> _logger;

    public OrganizationDeletedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<OrganizationDeletedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(OrganizationDeletedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.OrganizationManagement,
                action: AuditActions.OrganizationDeleted,
                userId: notification.OwnerId,
                performedBy: notification.DeletedBy,
                entityType: "Organization",
                entityId: notification.OrganizationId,
                additionalData: JsonSerializer.Serialize(new { code = notification.Code, name = notification.Name }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug("Audit log created for OrganizationDeletedEvent: {OrganizationId}", notification.OrganizationId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to write the audit row for OrganizationDeletedEvent: {OrganizationId}", notification.OrganizationId);
        }
    }
}
