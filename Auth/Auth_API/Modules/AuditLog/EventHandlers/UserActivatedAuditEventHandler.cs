using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Records an administrator bringing an account back to active.
/// </summary>
/// <remarks>Best-effort: the change has committed, and a failure here is logged, never rethrown.</remarks>
public class UserActivatedAuditEventHandler : INotificationHandler<UserActivatedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<UserActivatedAuditEventHandler> _logger;

    public UserActivatedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<UserActivatedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(UserActivatedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.UserManagement,
                action: AuditActions.UserActivated,
                userId: notification.UserId,
                performedBy: notification.ActivatedBy,
                entityType: "User",
                entityId: notification.UserId);

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug("Audit log created for UserActivatedEvent: {UserId}", notification.UserId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to write the audit row for UserActivatedEvent: {UserId}", notification.UserId);
        }
    }
}
