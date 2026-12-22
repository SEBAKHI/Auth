using Auth.Application.Interfaces;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Notifications.DeleteNotificationLayout;

/// <summary>
/// Deletes an application's notification layout; that application's emails then use the global
/// layout of the channel. The global layout is refused (<c>Notification.CannotDeleteGlobalLayout</c>).
/// </summary>
public sealed record DeleteNotificationLayoutCommand(Guid LayoutId) : IRequest<ErrorOr<Deleted>>, INeedsRecentSignIn
{
    /// <summary>The administrator deleting it (set by the endpoint).</summary>
    public Guid DeletedBy { get; init; }

    /// <summary>
    /// The session the administrator's token belongs to: this needs a recent proof of who they are.
    /// </summary>
    public Guid? ActorSessionId { get; init; }

    Guid INeedsRecentSignIn.ActorId => DeletedBy;
}
