using Auth.Application.DTOs;
using Auth.Application.Interfaces;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Notifications.PublishNotificationLayout;

/// <summary>
/// Command to publish a layout draft: the draft columns are copied to the
/// published columns in one atomic update and the send-path cache is evicted.
/// </summary>
public record PublishNotificationLayoutCommand(Guid LayoutId, DateTime ExpectedRevisionAt)
    : IRequest<ErrorOr<NotificationLayoutDto>>, INeedsRecentSignIn
{
    public Guid PublishedBy { get; init; }

    /// <summary>
    /// The session the administrator's token belongs to: this needs a recent proof of who they are.
    /// </summary>
    public Guid? ActorSessionId { get; init; }

    Guid INeedsRecentSignIn.ActorId => PublishedBy;
}
