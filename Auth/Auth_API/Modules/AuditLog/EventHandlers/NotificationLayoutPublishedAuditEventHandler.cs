using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Creates an audit log entry when a notification layout was published: it wraps every email of its
/// scope, so who put it live is on record as it is for a template.
/// </summary>
/// <remarks>
/// Best-effort, like its sibling for deleted layouts: the change has already committed, so a failure
/// here is logged and never propagated. The row never carries the layout's content.
/// </remarks>
public class NotificationLayoutPublishedAuditEventHandler : INotificationHandler<NotificationLayoutPublishedEvent>
{
    private static readonly JsonSerializerOptions Camel = new(JsonSerializerDefaults.Web);

    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<NotificationLayoutPublishedAuditEventHandler> _logger;

    public NotificationLayoutPublishedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<NotificationLayoutPublishedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(NotificationLayoutPublishedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Administration,
                action: AuditActions.NotificationLayoutPublished,
                performedBy: notification.TriggeredBy,
                applicationId: notification.ApplicationId,
                entityType: "NotificationLayout",
                entityId: notification.NotificationLayoutId,
                newValues: JsonSerializer.Serialize(
                    new { notification.Name, Channel = notification.Channel.ToString() }, Camel));

            await _auditLogRepository.CreateAsync(log, cancellationToken);
            _logger.LogDebug(
                "Audit log created for NotificationLayoutPublishedEvent {EventId}: layout {LayoutId}",
                notification.EventId, notification.NotificationLayoutId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Failed to write the audit row for NotificationLayoutPublishedEvent {EventId}: layout {LayoutId}",
                notification.EventId, notification.NotificationLayoutId);
        }
    }
}
