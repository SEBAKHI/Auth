using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace API_Gateway.Forwarding;

/// <summary>
/// Under <see cref="EdgeTrustMode.TrustedProxies"/>, how many requests from the proxy's networks kept their
/// connection's address, and why (OI-332 PR 2, decided 2026-12-19, R2-23). A wrong <c>ClientIpHeader</c>, a proxy
/// that does not add the proof, or a stranger on a CDN's shared ranges would otherwise leave every client behind the
/// proxy on its address, and nothing would say so.
/// </summary>
public sealed class EdgeProxyClientUnread
{
    /// <summary>How often the counts are written, and then started again.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    /// <summary>The fewest requests a report needs before its share can be a Warning.</summary>
    public const int WarningMinimumRequests = 20;

    private readonly Lock _gate = new();
    private readonly long[] _unread = new long[Enum.GetValues<EdgeClientUnread>().Length];
    private long _total;

    /// <summary>Counts one request from the proxy's networks, and why its client was not believed, when it was not.</summary>
    public void Count(EdgeClientUnread? unread)
    {
        lock (_gate)
        {
            _total++;
            if (unread is { } reason)
            {
                _unread[(int)reason]++;
            }
        }
    }

    /// <summary>The counts since the last call, which start again from zero.</summary>
    public (long Total, IReadOnlyDictionary<EdgeClientUnread, long> Unread) TakeCounts()
    {
        lock (_gate)
        {
            var unread = Enum.GetValues<EdgeClientUnread>().ToDictionary(reason => reason, reason => _unread[(int)reason]);
            var total = _total;
            Array.Clear(_unread);
            _total = 0;
            return (total, unread);
        }
    }

    /// <summary>Warning from half the requests on, once there are <see cref="WarningMinimumRequests"/>; else Information.</summary>
    public static LogLevel LevelFor(long unread, long total) =>
        total >= WarningMinimumRequests && unread * 2 >= total ? LogLevel.Warning : LogLevel.Information;
}

/// <summary>Writes <c>edge.proxy-client-unread</c> every five minutes; registered only under <see cref="EdgeTrustMode.TrustedProxies"/>.</summary>
public sealed class EdgeProxyClientUnreadReporter(
    EdgeProxyClientUnread counts,
    TimeProvider clock,
    ILogger<EdgeProxyClientUnreadReporter> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(EdgeProxyClientUnread.Interval, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            Report();
        }
    }

    /// <summary>Writes the counts since the last report, and starts them again.</summary>
    internal void Report()
    {
        var (total, unread) = counts.TakeCounts();
        var sum = unread.Values.Sum();
        var ratio = total == 0 ? 0d : (double)sum / total;
        logger.Log(
            EdgeProxyClientUnread.LevelFor(sum, total),
            "edge.proxy-client-unread: {Unread} of {Total} requests from the proxy's networks in the last five minutes " +
            "({Ratio:P0}) kept their connection's address: proof missing {ProofMissing}, proof wrong {ProofWrong}, header " +
            "missing {HeaderMissing}, header unreadable {HeaderUnreadable}, client inside the proxy's networks " +
            "{ClientInsideKnownNetworks}, client in a reserved range {ClientReserved}. Each was counted on the proxy's own " +
            "address, which every client behind it shares. A missing or wrong proof: the proxy's rule does not set the " +
            "proof header to Gateway:EdgeSecret (after a rotation, until the rule and this gateway both carry the new " +
            "value), or a caller on the proxy's shared ranges reaches this gateway without it. A missing or unreadable " +
            "header: EdgeTrust:ClientIpHeader names a header the proxy does not send. The secret itself is never written here.",
            sum,
            total,
            ratio,
            unread[EdgeClientUnread.ProofMissing],
            unread[EdgeClientUnread.ProofWrong],
            unread[EdgeClientUnread.HeaderMissing],
            unread[EdgeClientUnread.HeaderUnreadable],
            unread[EdgeClientUnread.ClientInsideKnownNetworks],
            unread[EdgeClientUnread.ClientReserved]);
    }
}
