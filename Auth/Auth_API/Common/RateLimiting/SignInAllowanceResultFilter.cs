using Microsoft.AspNetCore.Mvc.Filters;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// Answers a request that a limit decided inside its handler refused, after the rate limiter ran,
/// with the rate limiter's own refusal: a sign-in attempt above its network's allowance whose bot
/// check did not pass (OI-326 B1, <see cref="SignInAttemptContext"/>), and at the authorization
/// endpoint a pending request its source's ceiling refused or a code its person's budget refused
/// (OI-326 PR E, <see cref="AuthorizationRequestLimits"/>), and any request the server's Argon2id
/// gate refused before its handler ran (OI-329, <see cref="CapacityRefusal"/>). The handler, or the
/// gate in its place, returned at once with a placeholder error; this replaces that result before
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
        ApiVersionReportHeaders.RemoveWhenStarting(httpContext.Response, () => RefusalOf(httpContext) is not null);

        await next();
    }

    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (RefusalOf(context.HttpContext) is { } refusal)
        {
            RateLimitRefusal.Answer(context.HttpContext, refusal.Limiter, refusal.RetryAfter.TotalSeconds, refusal.Person);
            context.Cancel = true;
            return;
        }

        await next();
    }

    /// <summary>The refusal a handler, or the Argon2id gate before it, decided on this request, if any.</summary>
    private static SignInRefusal? RefusalOf(HttpContext context) =>
        context.RequestServices.GetService<SignInAttemptContext>()?.Refusal
        ?? context.RequestServices.GetService<AuthorizationRequestLimits>()?.Refusal
        ?? context.RequestServices.GetService<CapacityRefusal>()?.Refusal;
}
