using Auth.Application.Interfaces;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Notifications.DeleteNotificationTemplate;

/// <summary>
/// Command to delete a template with its whole version history. Forbidden for
/// the global template of a system type; app-scoped overrides are deletable
/// because the global fallback always exists.
/// </summary>
public record DeleteNotificationTemplateCommand(Guid TemplateId) : IRequest<ErrorOr<Deleted>>, INeedsRecentSignIn
{
    public Guid DeletedBy { get; init; }

    /// <summary>
    /// The session the administrator's token belongs to: this needs a recent proof of who they are.
    /// </summary>
    public Guid? ActorSessionId { get; init; }

    Guid INeedsRecentSignIn.ActorId => DeletedBy;
}
