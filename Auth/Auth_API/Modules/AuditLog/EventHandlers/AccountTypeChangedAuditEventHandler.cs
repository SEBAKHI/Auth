using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when an account moved between the team and the people who use the
/// applications: who moved whom, from where and to where.
/// </summary>
public class AccountTypeChangedAuditEventHandler : INotificationHandler<AccountTypeChangedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<AccountTypeChangedAuditEventHandler> _logger;

    public AccountTypeChangedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<AccountTypeChangedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(AccountTypeChangedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.UserManagement,
                action: AuditActions.UserAccountTypeChanged,
                userId: notification.UserId,
                performedBy: notification.ChangedBy,
                entityType: "User",
                entityId: notification.UserId,
                additionalData: JsonSerializer.Serialize(new
                {
                    from = notification.From.ToString(),
                    to = notification.To.ToString()
                }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug("Audit log created for AccountTypeChangedEvent: {UserId}", notification.UserId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to write the audit row for AccountTypeChangedEvent: {UserId}", notification.UserId);
        }
    }
}
