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
/// <para>
/// Registered first among the global filters, so no other result filter writes for a refused
/// request; the status-code pages then write the problem, as for every refusal of the limiter.
/// </para>
/// <para>
/// The limiter refuses before MVC runs; inside MVC, API versioning adds its report headers when the
/// response starts, and those alone would tell the two refusals apart. So the filter also runs as a
/// resource filter: its start callback is registered before the versioning filter's and, the
/// callbacks running last-registered first, removes those headers after it (as
/// <see cref="Errors.SameAnswerAsBlacklistAttribute"/> does for a 401).
/// </para>
/// </remarks>
public sealed class SignInAllowanceResultFilter : IAsyncResourceFilter, IAsyncResultFilter
{
    /// <summary>Its order among the global filters: before every other.</summary>
    public const int FilterOrder = int.MinValue;

    private static readonly string[] VersionReportHeaders = ["api-supported-versions", "api-deprecated-versions"];

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var httpContext = context.HttpContext;
        httpContext.Response.OnStarting(() =>
        {
            if (httpContext.RequestServices.GetService<SignInAttemptContext>() is { Refusal: not null })
            {
                foreach (var header in VersionReportHeaders)
                {
                    httpContext.Response.Headers.Remove(header);
                }
            }

            return Task.CompletedTask;
        });

        await next();
    }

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
