using Auth.Application.DTOs;
using Auth.Application.Interfaces;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Notifications.UnpublishNotificationTemplate;

/// <summary>
/// Command to unpublish a template. Forbidden for the global template of a
/// system type — critical auth flows depend on it.
/// </summary>
public record UnpublishNotificationTemplateCommand(Guid TemplateId, Guid ExpectedPublishedVersionId)
    : IRequest<ErrorOr<NotificationTemplateDetailDto>>, INeedsRecentSignIn
{
    public Guid UnpublishedBy { get; init; }

    /// <summary>
    /// The session the administrator's token belongs to: this needs a recent proof of who they are.
    /// </summary>
    public Guid? ActorSessionId { get; init; }

    Guid INeedsRecentSignIn.ActorId => UnpublishedBy;
}
