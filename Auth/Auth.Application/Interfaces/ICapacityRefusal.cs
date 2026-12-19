using ErrorOr;

namespace Auth.Application.Interfaces;

/// <summary>
/// A request the server's capacity refused before its handler ran (OI-329): the Argon2id gate had no
/// permit for it in time (<see cref="IArgon2idGate"/>). The API answers it with its rate limiter's own
/// refusal, and a sign-in attempt refused so gives its place in its network's allowance back uncounted:
/// nothing was guessed. Request-scoped; the API implements it.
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
}
