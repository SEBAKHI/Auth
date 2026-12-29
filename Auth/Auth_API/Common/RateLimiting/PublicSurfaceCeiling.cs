using System.Threading.RateLimiting;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// The ceiling of the <c>public-surface</c> policy: sixteen requests in flight for each endpoint that
/// names it, and no queue. Those are <c>/health</c>, <c>/ready</c> and the three discovery documents,
/// which answer without the gateway token.
/// </summary>
/// <remarks>
/// <para>
/// The process's ceiling, not a client's share: this is the one place the process meets anonymous
/// traffic it cannot attribute. Under <c>Legacy</c> a direct caller still chooses its forwarded address
/// (OI-332), and a partition per client would hand every request a fresh bucket.
/// </para>
/// <para>
/// Requests in flight rather than a window, because that is what shields the thread pool and, behind
/// <c>/ready</c>, the cached single-flight database probe. Sixteen is generous for any real probe
/// cadence (monitors ask every ten to thirty seconds), and a constant rather than a setting: it sizes
/// this process's own headroom, not tenant demand. A refusal is a 429 like every other policy's; a
/// monitor that sees one during a flood is seeing the truth.
/// </para>
/// <para>
/// One ceiling for each endpoint (S14), so that requests waiting on one of them refuse no other:
/// liveness and the signing keys answer while readiness waits for a slow database. Sixteen for each is
/// eighty in all, which the process bears: four of the five answer from memory, and a waiting
/// <c>/ready</c> holds a place, not a thread.
/// </para>
/// </remarks>
public static class PublicSurfaceCeiling
{
    /// <summary>
    /// The partition of the endpoint this request reached. Its key carries the settings version, like
    /// every other policy's, though nothing here is read from the settings, and the endpoint's own route
    /// pattern: never the path as the caller wrote it, because routing ignores case and a caller could
    /// then choose a partition.
    /// </summary>
    public static RateLimitPartition<string> Partition(HttpContext httpContext, int settingsVersion)
    {
        // The limiter asks for a policy only on an endpoint that names it, and all of those are routed.
        var endpoint = (RouteEndpoint)httpContext.GetEndpoint()!;

        return RateLimitPartition.GetConcurrencyLimiter(
            $"v{settingsVersion}:public-surface:{endpoint.RoutePattern.RawText}",
            _ => new ConcurrencyLimiterOptions { PermitLimit = 16, QueueLimit = 0 });
    }
}
