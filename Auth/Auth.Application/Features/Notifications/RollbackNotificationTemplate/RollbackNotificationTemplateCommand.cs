using Auth.Application.DTOs;
using Auth.Application.Interfaces;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Notifications.RollbackNotificationTemplate;

/// <summary>
/// Command to roll the published pointer back to a previous version. All
/// translations of that version return together — no cross-version mixing.
/// </summary>
public record RollbackNotificationTemplateCommand(Guid TemplateId, Guid TargetVersionId)
    : IRequest<ErrorOr<NotificationTemplateDetailDto>>, INeedsRecentSignIn
{
    public Guid RolledBackBy { get; init; }

    /// <summary>
    /// The session the administrator's token belongs to: this needs a recent proof of who they are.
    /// </summary>
    public Guid? ActorSessionId { get; init; }

    Guid INeedsRecentSignIn.ActorId => RolledBackBy;
}
