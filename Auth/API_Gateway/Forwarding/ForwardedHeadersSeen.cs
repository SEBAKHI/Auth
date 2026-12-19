using Auth.Shared.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace API_Gateway.Forwarding;

/// <summary>
/// E17 of OI-332 PR 2: under <see cref="EdgeTrustMode.None"/>, how many requests arrive carrying a header a
/// proxy or CDN adds. The gateway believes none of them; a large share says one stands in front of it, so every
/// client behind it would share that proxy's address until EdgeTrust names it.
/// </summary>
public sealed class ForwardedHeadersSeen
{
    /// <summary>How often the counts are written, and then started again.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    /// <summary>The fewest requests a report needs before its share can be a Warning.</summary>
    public const int WarningMinimumRequests = 20;

    /// <summary>
    /// The headers a proxy or CDN adds, counted and never believed. The three that only name a client (X-Real-IP,
    /// True-Client-IP, Forwarded) were added in the review of #234: the gateway removes them, and a proxy that
    /// sends only one of them collapses every client into one address too.
    /// </summary>
    public static readonly IReadOnlyList<string> ProxyHeaders =
    [
        ForwardedForProof.CoveredHeaderName,
        ClientHeaderNames.CfConnectingIp,
        ClientHeaderNames.CfRay,
        ClientHeaderNames.Via,
        ClientHeaderNames.RealIp,
        ClientHeaderNames.TrueClientIp,
        ClientHeaderNames.Forwarded,
    ];

    private readonly Lock _gate = new();
    private long _seen;
    private long _total;

    /// <summary>Counts one incoming request, and whether it carries a proxy's header.</summary>
    public void Count(HttpRequest request)
    {
        var seen = ProxyHeaders.Any(request.Headers.ContainsKey);
        lock (_gate)
        {
            _total++;
            if (seen)
            {
                _seen++;
            }
        }
    }

    /// <summary>The counts since the last call, which start again from zero.</summary>
    public (long Seen, long Total) TakeCounts()
    {
        lock (_gate)
        {
            var counts = (_seen, _total);
            _seen = 0;
            _total = 0;
            return counts;
        }
    }

    /// <summary>Warning from half the requests on, once there are <see cref="WarningMinimumRequests"/>; else Information.</summary>
    public static LogLevel LevelFor(long seen, long total) =>
        total >= WarningMinimumRequests && seen * 2 >= total ? LogLevel.Warning : LogLevel.Information;
}

/// <summary>Counts every request for <see cref="ForwardedHeadersSeen"/>; registered only under <see cref="EdgeTrustMode.None"/>.</summary>
public sealed class ForwardedHeadersSeenMiddleware(RequestDelegate next, ForwardedHeadersSeen counts)
{
    public Task InvokeAsync(HttpContext context)
    {
        counts.Count(context.Request);
        return next(context);
    }
}

/// <summary>Writes the line <c>edge.forwarded-headers-seen</c> every <see cref="ForwardedHeadersSeen.Interval"/>.</summary>
public sealed class ForwardedHeadersSeenReporter(
    ForwardedHeadersSeen counts,
    TimeProvider clock,
    ILogger<ForwardedHeadersSeenReporter> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(ForwardedHeadersSeen.Interval, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            Report();
        }
    }

    /// <summary>Writes the counts since the last report, and starts them again.</summary>
    internal void Report()
    {
        var (seen, total) = counts.TakeCounts();
        var ratio = total == 0 ? 0d : (double)seen / total;
        logger.Log(
            ForwardedHeadersSeen.LevelFor(seen, total),
            "edge.forwarded-headers-seen: {Seen} of {Total} requests in the last five minutes ({Ratio:P0}) carried a " +
            "header a proxy adds, while EdgeTrust:Mode is None: each was counted on its connection's address, and no " +
            "such header was believed. Near zero is expected where this gateway is the edge. A large share means a " +
            "proxy or CDN stands in front of it, and every client behind it shares that proxy's address: name its " +
            "networks under EdgeTrust with Mode TrustedProxies. Any caller can send these headers, so first confirm " +
            "that a proxy really stands in front, and take its networks from its operator, never from these requests.",
            seen,
            total,
            ratio);
    }
}
