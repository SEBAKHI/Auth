using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when a test message was sent: who sent it, to which address, and under which
/// subject. The body is not kept.
/// </summary>
/// <remarks>
/// Best-effort: the message has left and cannot be called back, so a failure to write the row is logged,
/// never propagated.
/// </remarks>
public class NotificationTestSentAuditEventHandler : INotificationHandler<NotificationTestSentEvent>
{
    private static readonly JsonSerializerOptions Camel = new(JsonSerializerDefaults.Web);

    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<NotificationTestSentAuditEventHandler> _logger;

    public NotificationTestSentAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<NotificationTestSentAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(NotificationTestSentEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Administration,
                action: AuditActions.NotificationTemplateTestSent,
                performedBy: notification.TriggeredBy,
                applicationId: notification.ApplicationId,
                entityType: "NotificationTemplate",
                entityId: notification.NotificationTemplateId,
                newValues: JsonSerializer.Serialize(
                    new
                    {
                        notification.VersionNumber,
                        notification.LanguageCode,
                        notification.RecipientEmail,
                        notification.Subject
                    },
                    Camel));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug(
                "Audit log created for NotificationTestSentEvent {EventId}: template {TemplateId}",
                notification.EventId, notification.NotificationTemplateId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Failed to write the audit row for NotificationTestSentEvent {EventId}: template {TemplateId}",
                notification.EventId, notification.NotificationTemplateId);
        }
    }
}
