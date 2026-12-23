using System.Text.Json;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Constants;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when a user recovers their account during the
/// grace window, cancelling the pending deletion.
/// </summary>
public class AccountDeletionCancelledAuditEventHandler : INotificationHandler<AccountDeletionCancelledEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<AccountDeletionCancelledAuditEventHandler> _logger;

    public AccountDeletionCancelledAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<AccountDeletionCancelledAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(AccountDeletionCancelledEvent notification, CancellationToken cancellationToken)
    {
        var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
            actionType: AuditActionTypes.UserManagement,
            action: AuditActions.UserDeletionCancelled,
            userId: notification.UserId,
            performedBy: notification.UserId,
            entityType: "User",
            entityId: notification.UserId,
            additionalData: JsonSerializer.Serialize(new { cancelledAtUtc = notification.CancelledAtUtc.ToString("O") }));

        await _auditLogRepository.CreateAsync(log, cancellationToken);
        _logger.LogDebug("Audit log created for AccountDeletionCancelledEvent: {UserId}", notification.UserId);
    }
}
