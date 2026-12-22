using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Events;
using Auth.Domain.Constants;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when a user account is unlocked.
/// </summary>
public class UserUnlockedAuditEventHandler : INotificationHandler<UserUnlockedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<UserUnlockedAuditEventHandler> _logger;

    public UserUnlockedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<UserUnlockedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(UserUnlockedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Security,
                action: AuditActions.UserUnlocked,
                userId: notification.UserId,
                performedBy: notification.UnlockedBy,
                entityType: "User",
                entityId: notification.UserId);

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug("Audit log created for UserUnlockedEvent: {UserId}", notification.UserId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Best-effort: the change has committed, and a failure here must not skip the handler that tells the person.
            _logger.LogError(ex, "Failed to write the audit row for UserUnlockedEvent: {UserId}", notification.UserId);
        }
    }
}
