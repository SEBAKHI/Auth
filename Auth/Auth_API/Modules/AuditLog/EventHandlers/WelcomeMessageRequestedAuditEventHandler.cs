using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Records that an administrator had the welcome message sent, when the account was added and each time
/// again.
/// </summary>
/// <remarks>Best-effort: the account is saved, and a failure here is logged, never rethrown.</remarks>
public class WelcomeMessageRequestedAuditEventHandler : INotificationHandler<WelcomeMessageRequestedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<WelcomeMessageRequestedAuditEventHandler> _logger;

    public WelcomeMessageRequestedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<WelcomeMessageRequestedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(WelcomeMessageRequestedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.UserManagement,
                action: AuditActions.UserWelcomeSent,
                userId: notification.UserId,
                performedBy: notification.RequestedBy,
                entityType: "User",
                entityId: notification.UserId);

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug("Audit log created for WelcomeMessageRequestedEvent: {UserId}", notification.UserId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to write the audit row for WelcomeMessageRequestedEvent: {UserId}", notification.UserId);
        }
    }
}
