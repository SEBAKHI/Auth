using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using ErrorOr;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// One request's refusal by the server's capacity before its handler ran (OI-329): the Argon2id gate had
/// no permit for it in time. <see cref="SignInAllowanceResultFilter"/> answers it with the rate limiter's
/// own refusal, and the request's sign-in attempt, if it is one, gives its place back uncounted. A
/// request whose caller left while it waited for a permit gives its place back too, and answers nothing.
/// Request-scoped.
/// </summary>
/// <remarks>
/// The refused request's pipeline needs an error to return, because a handler's result is an ErrorOr. It
/// returns <see cref="UserErrors.AccountLockedUntil"/> without a time, as the sign-in allowance's refusal
/// and the authorization endpoint's do, and the filter replaces that response with the rate limiter's 429
/// before anything of it is written: the same code, body and wait as any refusal of the limiter, and no
/// new code.
/// </remarks>
/// <param name="attempt">The request's sign-in attempt, told that nothing of it was checked.</param>
public sealed class CapacityRefusal(SignInAttemptContext attempt) : ICapacityRefusal
{
    /// <summary>The refusal to answer with the rate limiter's 429; null when there is none.</summary>
    public SignInRefusal? Refusal { get; private set; }

    /// <inheritdoc />
    public Error Refuse(string limiter, TimeSpan retryAfter)
    {
        Refusal = new SignInRefusal(limiter, retryAfter);
        attempt.NothingChecked();
        return SignInRefusal.Placeholder;
    }

    /// <inheritdoc />
    public void CallerLeft() => attempt.NothingChecked();
}
