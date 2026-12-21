namespace Auth.Application.Interfaces;

/// <summary>
/// A request an administrator makes only just after proving who they are: what it does cannot be
/// taken back, or would let whoever holds a session left open take the platform further.
/// </summary>
/// <remarks>
/// <see cref="Behaviors.RecentSignInBehavior{TRequest, TResponse}"/> refuses it before its handler
/// runs. A request whose need depends on what the database holds (a role given on the platform)
/// asks <see cref="Common.PlatformGrantProof"/> instead.
/// </remarks>
public interface INeedsRecentSignIn
{
    /// <summary>Who is asking.</summary>
    Guid ActorId { get; }

    /// <summary>The session the access token belongs to; null when the token names none, which is refused.</summary>
    Guid? ActorSessionId { get; }

    /// <summary>Whether this one needs the proof: a settings request does for some sections only.</summary>
    bool NeedsRecentSignIn => true;
}
