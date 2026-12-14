using Microsoft.AspNetCore.Mvc.Filters;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// Answers a sign-in attempt that the sign-in allowance refused after the rate limiter ran (OI-326
/// B1) with the rate limiter's own refusal: an account whose window of successes is full, or an
/// attempt above its network's allowance whose bot check did not pass. The handler returned at once
/// with a placeholder error (<see cref="SignInAttemptContext"/>); this replaces that result before
/// anything of it is written, through <see cref="RateLimitRefusal.Answer"/>.
/// </summary>
/// <remarks>
/// Registered first among the global filters, so no other result filter writes for a refused
/// request; the status-code pages then write the problem, as for every refusal of the limiter.
/// </remarks>
public sealed class SignInAllowanceResultFilter : IAsyncResultFilter
{
    /// <summary>Its order among the global filters: before every other.</summary>
    public const int FilterOrder = int.MinValue;

    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (context.HttpContext.RequestServices.GetService<SignInAttemptContext>() is { Refusal: { } refusal })
        {
            RateLimitRefusal.Answer(context.HttpContext, refusal.Limiter, refusal.RetryAfter.TotalSeconds);
            context.Cancel = true;
            return;
        }

        await next();
    }
}
