using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when a notification template was deleted. The row keeps the template's
/// notification type and channel, the only trace left of it.
/// </summary>
/// <remarks>
/// Best-effort, like its sibling for deleted layouts: the change has already committed, so a failure here is
/// logged and never propagated. The row never carries the template's content.
/// </remarks>
public class NotificationTemplateDeletedAuditEventHandler : INotificationHandler<NotificationTemplateDeletedEvent>
{
    private static readonly JsonSerializerOptions Camel = new(JsonSerializerDefaults.Web);

    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<NotificationTemplateDeletedAuditEventHandler> _logger;

    public NotificationTemplateDeletedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<NotificationTemplateDeletedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(NotificationTemplateDeletedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Administration,
                action: AuditActions.NotificationTemplateDeleted,
                performedBy: notification.TriggeredBy,
                applicationId: notification.ApplicationId,
                entityType: "NotificationTemplate",
                entityId: notification.NotificationTemplateId,
                oldValues: JsonSerializer.Serialize(
                    new { notification.TypeCode, Channel = notification.Channel.ToString() }, Camel));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug(
                "Audit log created for NotificationTemplateDeletedEvent {EventId}: template {TemplateId}",
                notification.EventId, notification.NotificationTemplateId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Failed to write the audit row for NotificationTemplateDeletedEvent {EventId}: template {TemplateId}",
                notification.EventId, notification.NotificationTemplateId);
        }
    }
}
