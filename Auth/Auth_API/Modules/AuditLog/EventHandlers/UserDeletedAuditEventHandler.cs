using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Events;
using Auth.Domain.Constants;
using MediatR;
using System.Text.Json;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when a user account is deleted.
/// </summary>
public class UserDeletedAuditEventHandler : INotificationHandler<UserDeletedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<UserDeletedAuditEventHandler> _logger;

    public UserDeletedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<UserDeletedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(UserDeletedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.UserManagement,
                action: AuditActions.UserDeleted,
                userId: notification.UserId,
                performedBy: notification.DeletedBy,
                entityType: "User",
                entityId: notification.UserId,
                additionalData: JsonSerializer.Serialize(new { email = notification.Email }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug("Audit log created for UserDeletedEvent: {UserId}", notification.UserId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Best-effort: the change has committed, and a failure here must not skip the handler that tells the person.
            _logger.LogError(ex, "Failed to write the audit row for UserDeletedEvent: {UserId}", notification.UserId);
        }
    }
}
