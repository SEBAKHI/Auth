using System.Text.Json;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Constants;
using MediatR;

namespace Auth_API.Modules.AuditLog.EventHandlers;

/// <summary>
/// Records that a platform key was actually rotated or replaced.
/// </summary>
/// <remarks>
/// The only durable record of the most destructive operation the admin API
/// offers. Nothing about the key material is logged — not the value, not the
/// digest the confirmation was bound to — only that this operation ran, who ran
/// it, and which confirmation was spent on it.
/// </remarks>
public class SecretOperationExecutedAuditEventHandler
    : INotificationHandler<SecretOperationExecutedEvent>
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ILogger<SecretOperationExecutedAuditEventHandler> _logger;

    public SecretOperationExecutedAuditEventHandler(
        IAuditLogRepository auditLogRepository,
        ILogger<SecretOperationExecutedAuditEventHandler> logger)
    {
        _auditLogRepository = auditLogRepository;
        _logger = logger;
    }

    public async Task Handle(
        SecretOperationExecutedEvent notification,
        CancellationToken cancellationToken)
    {
        try
        {
            var log = Auth.Domain.Entities.AuditLog.CreateSuccess(
                actionType: AuditActionTypes.Administration,
                action: AuditActions.SecretsOperationExecuted,
                performedBy: notification.ExecutedBy,
                entityType: "SecretOperationChallenge",
                entityId: notification.ChallengeId,
                // A keyring change also records which action ran and on which key: an HMAC key by
                // id (S11), a signing key by kid (S12); every other operation keeps the record it
                // always had.
                newValues: notification.Action is not { } action
                    ? JsonSerializer.Serialize(new
                    {
                        operation = notification.Operation.ToString()
                    })
                    : notification.KeyId is { } keyId
                        ? JsonSerializer.Serialize(new
                        {
                            operation = notification.Operation.ToString(),
                            action = action.ToString(),
                            keyId
                        })
                        : JsonSerializer.Serialize(new
                        {
                            operation = notification.Operation.ToString(),
                            action = action.ToString(),
                            target = notification.Target
                        }));

            await _auditLogRepository.CreateAsync(log, cancellationToken);

            _logger.LogDebug(
                "Audit log created for SecretOperationExecutedEvent ({Operation}) by {ExecutedBy}",
                notification.Operation, notification.ExecutedBy);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The operation ran and stands, so with no row this line is the record of it: which one, on which key, and who.
            _logger.LogError(
                ex,
                "{Operation} ({Action}, key {Key}, challenge {ChallengeId}) was run by user {ExecutedBy}, but its audit row could not be written. The change stands; this log line is the record of it.",
                notification.Operation, notification.Action, notification.KeyId ?? notification.Target?.ToString(), notification.ChallengeId, notification.ExecutedBy);
        }
    }
}
