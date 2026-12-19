using ErrorOr;

namespace Auth.Application.Interfaces;

/// <summary>
/// A request the server's capacity refused before its handler ran (OI-329): the Argon2id gate had no
/// permit for it in time (<see cref="IArgon2idGate"/>), or its caller left while it waited for one. The
/// API answers a refusal with its rate limiter's own refusal, and a sign-in attempt refused so, or left
/// so, gives its place in its network's allowance back uncounted: nothing was guessed. Request-scoped;
/// the API implements it.
/// </summary>
public interface ICapacityRefusal
{
    /// <summary>
    /// Records the refusal, and returns the error the request's pipeline returns in place of its
    /// handler's result. That error never reaches the client: the API replaces the response before
    /// anything of it is written.
    /// </summary>
    /// <param name="limiter">What the refusal's log line names.</param>
    /// <param name="retryAfter">What the client is told to wait.</param>
    Error Refuse(string limiter, TimeSpan retryAfter);

    /// <summary>
    /// Records that the request's caller left while it waited for a permit, before its handler ran
    /// (OI-329, Q4; deviation 494 (a)): nothing of it was checked, as for a refusal. Nothing is
    /// answered: the caller's cancellation is still thrown.
    /// </summary>
    void CallerLeft();
}
