using System.Net;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace API_Gateway.Forwarding;

/// <summary>
/// What <see cref="EdgeProxyClientUnread"/> counted in one window: the requests from the proxy's networks, the reasons
/// some kept their connection's address, and the requests with the valid proof from outside those networks, with the
/// first networks they came from.
/// </summary>
public sealed record EdgeProxyClientCounts(
    long Total,
    IReadOnlyDictionary<EdgeClientUnread, long> Unread,
    long ProvenFromOutside,
    IReadOnlyList<IPNetwork> OutsideNetworks);

/// <summary>
/// Under <see cref="EdgeTrustMode.TrustedProxies"/>, how many requests from the proxy's networks kept their
/// connection's address, and why (OI-332 PR 2, decided 2026-12-19, R2-23). A wrong <c>ClientIpHeader</c>, a proxy
/// that does not add the proof, or a stranger on a CDN's shared ranges would otherwise leave every client behind the
/// proxy on its address, and nothing would say so. Also the requests with the valid proof from outside those networks
/// (review of #234), kept apart from the share.
/// </summary>
public sealed class EdgeProxyClientUnread
{
    /// <summary>How often the counts are written, and then started again.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    /// <summary>The fewest requests a report needs before its share can be a Warning.</summary>
    public const int WarningMinimumRequests = 20;

    /// <summary>The most networks a report names for the valid proofs from outside.</summary>
    public const int OutsideNetworksNamed = 5;

    // The reasons a stranger cannot cause: each comes only after the proof verified, so the proxy itself sent the
    // request, and one is a Warning (review of #234).
    private static readonly EdgeClientUnread[] AfterAValidProof =
        [EdgeClientUnread.HeaderMissing, EdgeClientUnread.HeaderUnreadable, EdgeClientUnread.ClientReserved];

    private readonly Lock _gate = new();
    private readonly long[] _unread = new long[Enum.GetValues<EdgeClientUnread>().Length];
    private readonly List<IPNetwork> _outsideNetworks = [];
    private long _total;
    private long _provenFromOutside;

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

    /// <summary>
    /// Counts one request with the valid proof from a connection outside the proxy's networks, and that connection's
    /// network: never in the total, whose share speaks for the proxy's own requests.
    /// </summary>
    public void CountProvenFromOutside(IPNetwork network)
    {
        lock (_gate)
        {
            _provenFromOutside++;
            if (_outsideNetworks.Count < OutsideNetworksNamed && !_outsideNetworks.Contains(network))
            {
                _outsideNetworks.Add(network);
            }
        }
    }

    /// <summary>The counts since the last call, which start again from zero.</summary>
    public EdgeProxyClientCounts TakeCounts()
    {
        lock (_gate)
        {
            var counts = new EdgeProxyClientCounts(
                _total,
                Enum.GetValues<EdgeClientUnread>().ToDictionary(reason => reason, reason => _unread[(int)reason]),
                _provenFromOutside,
                [.. _outsideNetworks]);
            Array.Clear(_unread);
            _total = 0;
            _provenFromOutside = 0;
            _outsideNetworks.Clear();
            return counts;
        }
    }

    /// <summary>The share's rule: Warning from half the requests on, once there are <see cref="WarningMinimumRequests"/>; else Information.</summary>
    public static LogLevel LevelFor(long unread, long total) =>
        total >= WarningMinimumRequests && unread * 2 >= total ? LogLevel.Warning : LogLevel.Information;

    /// <summary>
    /// The line's level: Warning from the first request with the valid proof from outside the networks, or the first
    /// header missing or unreadable or client reserved, which only the proxy sends; else the share's rule.
    /// </summary>
    public static LogLevel LevelOf(EdgeProxyClientCounts counts) =>
        counts.ProvenFromOutside > 0 || AfterAValidProof.Any(reason => counts.Unread[reason] > 0)
            ? LogLevel.Warning
            : LevelFor(counts.Unread.Values.Sum(), counts.Total);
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
        var taken = counts.TakeCounts();
        var unread = taken.Unread;
        var sum = unread.Values.Sum();
        var ratio = taken.Total == 0 ? 0d : (double)sum / taken.Total;
        logger.Log(
            EdgeProxyClientUnread.LevelOf(taken),
            "edge.proxy-client-unread: {Unread} of {Total} requests from the proxy's networks in the last five minutes " +
            "({Ratio:P0}) kept their connection's address: proof missing {ProofMissing}, proof wrong {ProofWrong}, header " +
            "missing {HeaderMissing}, header unreadable {HeaderUnreadable}, client inside the proxy's networks " +
            "{ClientInsideKnownNetworks}, client in a reserved range {ClientReserved}; and {ProvenFromOutside} requests " +
            "with the valid proof came from networks EdgeTrust:KnownNetworks does not name ({OutsideNetworks}). Each was " +
            "counted on its connection's address, which every client behind it shares. The valid proof from outside the " +
            "networks: only a holder of the secret sends it, so the proxy connects from a range the list misses (check it " +
            "against the ranges the proxy publishes, and add it), or the secret has leaked (rotate it). A missing or " +
            "unreadable header, or a client in a reserved range: these come only after the valid proof, so the proxy " +
            "sends them: EdgeTrust:ClientIpHeader names a header the proxy does not send, or the proxy writes an address " +
            "no client has (its Pseudo IPv4 in the overwrite form). A missing or wrong proof: the proxy's rule does not " +
            "set the proof header to Gateway:EdgeSecret (after a rotation, until the rule and this gateway both carry " +
            "the new value), or a caller on the proxy's shared ranges reaches this gateway without it. The secret itself " +
            "is never written here.",
            sum,
            taken.Total,
            ratio,
            unread[EdgeClientUnread.ProofMissing],
            unread[EdgeClientUnread.ProofWrong],
            unread[EdgeClientUnread.HeaderMissing],
            unread[EdgeClientUnread.HeaderUnreadable],
            unread[EdgeClientUnread.ClientInsideKnownNetworks],
            unread[EdgeClientUnread.ClientReserved],
            taken.ProvenFromOutside,
            taken.OutsideNetworks.Count == 0 ? "none" : string.Join(", ", taken.OutsideNetworks));
    }
}
