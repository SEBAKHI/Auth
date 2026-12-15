using Microsoft.AspNetCore.Mvc.Filters;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// Answers a sign-in attempt that the sign-in allowance refused after the rate limiter ran (OI-326
/// B1) with the rate limiter's own refusal: an attempt above its network's allowance whose bot
/// check did not pass. The handler returned at once with a placeholder error
/// (<see cref="SignInAttemptContext"/>); this replaces that result before anything of it is
/// written, through <see cref="RateLimitRefusal.Answer"/>.
/// </summary>
/// <remarks>
/// <para>
/// Registered first among the global filters, so no other result filter writes for a refused
/// request; the status-code pages then write the problem, as for every refusal of the limiter.
/// </para>
/// <para>
/// The limiter refuses before MVC runs; inside MVC, API versioning adds its report headers when the
/// response starts, and those alone would tell the two refusals apart. So the filter also runs as a
/// resource filter, and removes those headers through <see cref="ApiVersionReportHeaders"/>, as
/// <see cref="Errors.SameAnswerAsBlacklistAttribute"/> does for a 401.
/// </para>
/// </remarks>
public sealed class SignInAllowanceResultFilter : IAsyncResourceFilter, IAsyncResultFilter
{
    /// <summary>Its order among the global filters: before every other.</summary>
    public const int FilterOrder = int.MinValue;

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var httpContext = context.HttpContext;
        ApiVersionReportHeaders.RemoveWhenStarting(
            httpContext.Response,
            () => httpContext.RequestServices.GetService<SignInAttemptContext>() is { Refusal: not null });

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
