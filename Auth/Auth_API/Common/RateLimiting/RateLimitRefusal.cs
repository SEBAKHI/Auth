using System.Globalization;
using System.Threading.RateLimiting;
using Auth.Shared.Diagnostics;
using Auth.Shared.Http;
using Auth.Shared.Http.ErrorContract;
using Auth.Shared.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// The one answer this host gives a request its rate limiting refused: the rejection line, the
/// status and the wait. The rate limiter's own rejection handler and the sign-in allowance's
/// refusals decided after it (<see cref="SignInAllowanceResultFilter"/>) both answer through it, so
/// a client and an operator see one refusal however it was decided (OI-326 B1).
/// </summary>
public static class RateLimitRefusal
{
    /// <summary>The category of the rejection line.</summary>
    public const string LoggerCategory = "Auth_API.RateLimiting";

    /// <summary>The rate limiter's rejection handler (<c>options.OnRejected</c>).</summary>
    public static ValueTask OnRejected(OnRejectedContext context, CancellationToken cancellationToken)
    {
        // Window policies attach RetryAfter; the image-upload and public-surface
        // concurrency policies cannot (a slot frees when work finishes, not on a
        // clock), so their rejections land on the fallback. A few seconds is the
        // honest hint there — sixty would tell a console user to wait a minute
        // for a queue that drains in one.
        var retryAfterSeconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? retryAfter.TotalSeconds
            : 5;

        // Name the allowance that ran out. Unambiguous in this process, and only
        // here: there is no GlobalLimiter in this host (see the note at the top
        // of the limiter block in Program.cs), so the sole limiter that can refuse a
        // request is the named policy its endpoint opted into. A null policy would
        // mean a refusal arrived from a limiter no endpoint asked for, which is not
        // a state this configuration can reach — so it is logged as "unnamed"
        // rather than silently treated as one of the known buckets.
        Answer(
            context.HttpContext,
            // A refusal by a /48 bucket says so: a neighbour's traffic may have spent it (OI-326).
            (RateLimitRejectionLog.PolicyOf(context.HttpContext) ?? "unnamed")
                // A partition the barrier counts apart says so (OI-326 B3), as at the gateway: its
                // refusal is not the network's.
                + (BrowserRequestBarrier.CountedApart(context.HttpContext) is { } apart ? ":" + apart : "")
                + (RateLimitWideLayer.Refused(context.Lease) ? "/48" : ""),
            retryAfterSeconds);

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Refuses <paramref name="context"/> as the rate limiter does: writes the rejection line, sets
    /// the status and the wait, and writes no body.
    /// </summary>
    /// <param name="context">The refused request; nothing of its response may be written yet.</param>
    /// <param name="limiter">The allowance that ran out, as the rejection line names it.</param>
    /// <param name="retryAfterSeconds">What the client is told to wait.</param>
    public static void Answer(HttpContext context, string limiter, double retryAfterSeconds)
    {
        RateLimitRejectionLog.Write(
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(LoggerCategory),
            context,
            limiter,
            // The network, as the gateway logs it: one string finds a client in both hosts' lines.
            RateLimitAddress.Parse(context.ResolveClientAddress().Address).Network,
            retryAfterSeconds);

        // No body of its own (ADR 0001): the status-code pages write the problem, with
        // Http.RateLimited and the status, like the gateway's refusal of the same request.
        // The wait travels only in Retry-After, rounded up so a client never retries early.
        // A refusal decided inside a handler arrives with the handler's placeholder recorded
        // for the problem's code: a refusal of the limiter carries the transport code alone.
        context.Items.Remove(ProblemItems.Code);
        context.Items.Remove(ProblemItems.Args);
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter =
            ((int)Math.Ceiling(retryAfterSeconds)).ToString(CultureInfo.InvariantCulture);
    }
}
