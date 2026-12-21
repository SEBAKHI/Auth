using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Records an administrator setting or removing the picture of somebody else's account.
/// </summary>
/// <remarks>Best-effort: the change has committed, and a failure here is logged, never rethrown.</remarks>
public class UserProfileImageChangedAuditEventHandler : INotificationHandler<UserProfileImageChangedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<UserProfileImageChangedAuditEventHandler> _logger;

    public UserProfileImageChangedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<UserProfileImageChangedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(UserProfileImageChangedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.UserManagement,
                action: AuditActions.UserProfileImageChanged,
                userId: notification.UserId,
                performedBy: notification.ChangedBy,
                entityType: "User",
                entityId: notification.UserId,
                additionalData: JsonSerializer.Serialize(new { removed = notification.Removed }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug("Audit log created for UserProfileImageChangedEvent: {UserId}", notification.UserId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to write the audit row for UserProfileImageChangedEvent: {UserId}", notification.UserId);
        }
    }
}
