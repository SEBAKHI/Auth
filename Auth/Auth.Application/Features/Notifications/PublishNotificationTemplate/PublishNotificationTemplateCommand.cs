using Auth.Application.DTOs;
using Auth.Application.Interfaces;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Notifications.PublishNotificationTemplate;

/// <summary>
/// Command to publish the pending draft. Every translation is rendered against
/// the type's sample data first (syntax + unknown-variable gate), so a broken
/// template can never go live.
/// </summary>
public record PublishNotificationTemplateCommand(
    Guid TemplateId,
    Guid ExpectedDraftVersionId,
    DateTime ExpectedRevisionAt)
    : IRequest<ErrorOr<NotificationTemplateDetailDto>>, INeedsRecentSignIn
{
    public Guid PublishedBy { get; init; }

    /// <summary>
    /// The session the administrator's token belongs to: this needs a recent proof of who they are.
    /// </summary>
    public Guid? ActorSessionId { get; init; }

    Guid INeedsRecentSignIn.ActorId => PublishedBy;
}
