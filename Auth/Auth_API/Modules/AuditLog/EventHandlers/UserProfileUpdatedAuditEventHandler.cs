using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Records an administrator's change of an account's details, with each value before and after.
/// </summary>
/// <remarks>Best-effort: the change has committed, and a failure here is logged, never rethrown.</remarks>
public class UserProfileUpdatedAuditEventHandler : INotificationHandler<UserProfileUpdatedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<UserProfileUpdatedAuditEventHandler> _logger;

    public UserProfileUpdatedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<UserProfileUpdatedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(UserProfileUpdatedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.UserManagement,
                action: AuditActions.UserUpdated,
                userId: notification.UserId,
                performedBy: notification.UpdatedBy,
                entityType: "User",
                entityId: notification.UserId,
                oldValues: JsonSerializer.Serialize(notification.Changes.ToDictionary(change => change.Field, change => change.From)),
                newValues: JsonSerializer.Serialize(notification.Changes.ToDictionary(change => change.Field, change => change.To)));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug("Audit log created for UserProfileUpdatedEvent: {UserId}", notification.UserId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to write the audit row for UserProfileUpdatedEvent: {UserId}", notification.UserId);
        }
    }
}
