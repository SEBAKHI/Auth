using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Events;
using Auth.Domain.Constants;
using MediatR;
using System.Text.Json;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when a user account is locked.
/// </summary>
public class UserLockedAuditEventHandler : INotificationHandler<UserLockedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<UserLockedAuditEventHandler> _logger;

    public UserLockedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<UserLockedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(UserLockedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Security,
                action: AuditActions.UserLocked,
                userId: notification.UserId,
                performedBy: notification.LockedBy,
                entityType: "User",
                entityId: notification.UserId,
                // Serialized, never interpolated: the reason is free text.
                additionalData: JsonSerializer.Serialize(new
                {
                    lockoutEnd = notification.LockoutEnd?.ToString("o") ?? "indefinite",
                    reason = notification.Reason
                }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug("Audit log created for UserLockedEvent: {UserId}", notification.UserId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Best-effort: the change has committed, and a failure here must not skip the handler that tells the person.
            _logger.LogError(ex, "Failed to write the audit row for UserLockedEvent: {UserId}", notification.UserId);
        }
    }
}
