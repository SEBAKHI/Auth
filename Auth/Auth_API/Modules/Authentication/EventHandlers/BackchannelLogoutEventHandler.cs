using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using MediatR;

namespace Auth_API.Modules.Authentication.EventHandlers;

/// <summary>
/// Turns the sessions a path ended into back-channel logout notices (OI-155 PR B2): one per
/// session an application may hold, queued for the background sender. Nothing for a session the
/// application ended itself (<see cref="SessionEndOrigin.ThisApplication"/>), nor for a platform
/// app's own sign-in when the path knew it was one.
/// </summary>
/// <remarks>
/// Best effort: a notice that cannot be queued is logged and dropped, and the application learns
/// at its next refresh, as before back-channel logout. It never waits, never does I/O and never
/// throws: it runs inside the request that ended the sessions, after its writes, and must leave
/// that request's answer and timing as they were.
/// </remarks>
public sealed class BackchannelLogoutEventHandler : INotificationHandler<SessionsEndedEvent>
{
    private readonly IBackchannelLogoutQueue _queue;
    private readonly ILogger<BackchannelLogoutEventHandler> _logger;

    public BackchannelLogoutEventHandler(IBackchannelLogoutQueue queue, ILogger<BackchannelLogoutEventHandler> logger)
    {
        _queue = queue;
        _logger = logger;
    }

    public Task Handle(SessionsEndedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            if (notification.Origin == SessionEndOrigin.ThisApplication)
            {
                return Task.CompletedTask;
            }

            foreach (var session in notification.Sessions)
            {
                // A known null is a platform app's own sign-in: there is no application to tell.
                if (notification.ApplicationsKnown && session.ApplicationId is null)
                {
                    continue;
                }

                _queue.TryEnqueue(new BackchannelLogoutNotice(session.SessionId, notification.UserId, session.ApplicationId));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "Could not queue the back-channel logout notices of SessionsEndedEvent {EventId} ({SessionCount} sessions); the applications learn at their next refresh",
                notification.EventId, notification.Sessions.Count);
        }

        return Task.CompletedTask;
    }
}
