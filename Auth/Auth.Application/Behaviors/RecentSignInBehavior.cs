using Auth.Application.Interfaces;
using ErrorOr;
using MediatR;

namespace Auth.Application.Behaviors;

/// <summary>
/// MediatR pipeline behavior that refuses a request marked <see cref="INeedsRecentSignIn"/> unless
/// its administrator signed in, or proved themself again in the same session, no longer ago than
/// <c>TwoFactor:ReauthenticationMaxAgeMinutes</c>. Chosen by its type constraint: the container
/// builds it for marked requests only.
/// </summary>
/// <remarks>
/// It asks for the proof the person's own sign-in asks for, never for a second factor they do not
/// have. The answer is <c>Auth.ReauthenticationRequired</c>, and the handler never ran: nothing was
/// read about the account and nothing was written, so the console sends the same request again after
/// the proof.
/// </remarks>
public sealed class RecentSignInBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : INeedsRecentSignIn
    where TResponse : IErrorOr
{
    private readonly IReauthenticationGuard _reauthenticationGuard;

    public RecentSignInBehavior(IReauthenticationGuard reauthenticationGuard)
    {
        _reauthenticationGuard = reauthenticationGuard;
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        if (request.NeedsRecentSignIn)
        {
            var recent = await _reauthenticationGuard.EnsureRecentSignInAsync(
                request.ActorId, request.ActorSessionId, cancellationToken);
            if (recent.IsError)
            {
                return (dynamic)recent.Errors;
            }
        }

        return await next();
    }
}
