using System.Threading.RateLimiting;
using Auth.Shared.Diagnostics;
using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using Auth_API.Common.Middleware;
using Microsoft.AspNetCore.RateLimiting;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// The one answer this host gives a request its rate limiting refused, through the refusal both hosts
/// share (<see cref="RateLimitRejection"/>). The rate limiter's own rejection handler and the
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
        var hasClock = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter);
        var retryAfterSeconds = hasClock ? retryAfter.TotalSeconds : 5;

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
            (RateLimitRejection.PolicyOf(context.HttpContext) ?? "unnamed")
                // A partition the barrier counts apart says so (OI-326 B3), as at the gateway: its
                // refusal is not the network's.
                + (BrowserRequestBarrier.CountedApart(context.HttpContext) is { } apart ? ":" + apart : "")
                + (RateLimitWideLayer.Refused(context.Lease) ? "/48" : ""),
            retryAfterSeconds,
            // Those concurrency policies are the process's own ceiling: somebody else's uploads may have filled it,
            // so nobody is named there.
            hasClock ? CountedPerson(context.HttpContext) : null);

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The person a window policy counted this request on, as its partition did: the one a rate-limit identity names
    /// on the token policy, or the subject every other policy counts. Null when it counted a network or an application.
    /// </summary>
    private static string? CountedPerson(HttpContext context) =>
        RateLimitIdentityHolder.Of(context)
        ?? RateLimitSubject.Caller(context, RateLimitAddress.Parse(context.ResolveClientAddress().Address)).PersonId;

    /// <summary>
    /// Refuses <paramref name="context"/> as the rate limiter does, naming the client by the address
    /// this host resolved for it.
    /// </summary>
    /// <param name="context">The refused request; nothing of its response may be written yet.</param>
    /// <param name="limiter">The allowance that ran out, as the rejection line names it.</param>
    /// <param name="retryAfterSeconds">What the limiter says is left to wait.</param>
    /// <param name="person">The person whose own allowance ran out; null when it was nobody's own.</param>
    public static void Answer(HttpContext context, string limiter, double retryAfterSeconds, string? person) =>
        RateLimitRejection.Refuse(
            context,
            LoggerCategory,
            limiter,
            RateLimitAddress.Parse(context.ResolveClientAddress().Address),
            person,
            retryAfterSeconds);
}
