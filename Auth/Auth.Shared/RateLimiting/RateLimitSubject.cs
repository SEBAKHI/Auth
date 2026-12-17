using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace Auth.Shared.RateLimiting;

/// <summary>
/// The network a rate-limit bucket counts on when no narrower identity is verified (OI-326,
/// OI-149): an IPv4 address as it is, an IPv6 address as its /64, or <c>unknown</c>. An IPv6
/// address also names its /48, which the second layer counts on (<see cref="RateLimitWideLayer"/>).
/// </summary>
/// <remarks>
/// <para>
/// Built only by parsing, so no text a caller sent can become a key as it is: the port and the
/// zone are dropped; an IPv4 address written in IPv6 form (<c>::ffff:203.0.113.7</c>) is read as
/// IPv4 before any prefix is taken, or every IPv4 client of a dual-stack listener would share
/// <c>::/64</c>; and a text that is not an address is <c>unknown</c>.
/// </para>
/// <para>
/// Per /64 because one IPv6 machine holds a whole /64 and can send each request from another of
/// its addresses: a bucket per address would never fill.
/// </para>
/// </remarks>
public sealed class RateLimitAddress
{
    private RateLimitAddress(string network, string? wideNetwork)
    {
        Network = network;
        WideNetwork = wideNetwork;
    }

    /// <summary>A request without an address, or with a text that is not one: one shared bucket.</summary>
    public static RateLimitAddress Unknown { get; } = new("unknown", null);

    /// <summary>What the bucket counts on: <c>203.0.113.7</c>, <c>2001:db8:1:2::/64</c> or <c>unknown</c>.</summary>
    public string Network { get; }

    /// <summary>The IPv6 /48 of the second layer, <c>2001:db8:1::/48</c>; null for IPv4 and unknown.</summary>
    public string? WideNetwork { get; }

    /// <summary>
    /// Reads an address as a forwarded header or a socket states it: <c>203.0.113.7</c>,
    /// <c>203.0.113.7:51234</c>, <c>2001:db8::7</c>, <c>[2001:db8::7]:443</c>,
    /// <c>2001:db8::7%eth0</c>. A port that is not digits, a zone on an IPv4 address, and any text
    /// <see cref="IPAddress"/> does not read as an address are <see cref="Unknown"/>. Not every
    /// accepted text is canonical: <see cref="IPAddress"/> also reads shorthand forms such as
    /// <c>203.1</c> or a hexadecimal part, each as one address, so each still counts on that one
    /// address's bucket, never a bucket of its own.
    /// </summary>
    public static RateLimitAddress Parse(string? text)
    {
        var address = text?.Trim();
        if (string.IsNullOrEmpty(address))
        {
            return Unknown;
        }

        if (address.StartsWith('['))
        {
            // [2001:db8::7]:443 or [2001:db8::7], and nothing else after the bracket.
            var close = address.IndexOf(']');
            if (close < 0 || !IsPortOrNothing(address.AsSpan(close + 1)))
            {
                return Unknown;
            }

            address = address[1..close];
        }
        else
        {
            // One colon is an IPv4 address and its port; an IPv6 address has at least two.
            var colon = address.IndexOf(':');
            if (colon > 0 && address.IndexOf(':', colon + 1) < 0)
            {
                if (!IsPortOrNothing(address.AsSpan(colon)))
                {
                    return Unknown;
                }

                address = address[..colon];
            }
        }

        // A zone names an IPv6 interface; an IPv4 address has none.
        var zone = address.IndexOf('%');
        if (zone >= 0)
        {
            if (!address.Contains(':'))
            {
                return Unknown;
            }

            address = address[..zone];
        }

        return IPAddress.TryParse(address, out var parsed) ? From(parsed) : Unknown;
    }

    /// <summary>The network <paramref name="address"/> counts on; <see cref="Unknown"/> for none.</summary>
    public static RateLimitAddress From(IPAddress? address)
    {
        if (address is null)
        {
            return Unknown;
        }

        // Before any prefix: ::ffff:203.0.113.7 is the IPv4 client 203.0.113.7.
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => new RateLimitAddress(address.ToString(), null),
            AddressFamily.InterNetworkV6 => new RateLimitAddress(Prefix(address, 64), Prefix(address, 48)),
            _ => Unknown
        };
    }

    /// <summary>The first <paramref name="bits"/> bits of an IPv6 address, the rest zero, with the length.</summary>
    private static string Prefix(IPAddress address, int bits)
    {
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, bits / 8, bytes.Length - bits / 8);
        return $"{new IPAddress(bytes)}/{bits}";
    }

    /// <summary>Nothing, or a colon and a port of one to five digits.</summary>
    private static bool IsPortOrNothing(ReadOnlySpan<char> rest) =>
        rest.IsEmpty
        || (rest.Length is >= 2 and <= 6 && rest[0] == ':' && rest[1..].IndexOfAnyExceptInRange('0', '9') < 0);
}

/// <summary>
/// What one request counts on in a rate-limit bucket (OI-326): the narrowest identity the server
/// verified at that point, otherwise the client's network.
/// </summary>
/// <remarks>
/// <para>
/// Keys: <c>{prefix}ip:{network}</c>, <c>{prefix}sub:{subject}</c> and, for the second layer,
/// <c>{prefix}ip48:{network}</c>. The prefix is the caller's, the settings version first
/// (<c>v{version}:</c>), so a saved limit opens fresh partitions as before. An address key and a
/// person key never spell each other: they differ in the word after the prefix.
/// </para>
/// <para>
/// A person is counted only by <see cref="Caller"/>, and only on an endpoint that requires one
/// (invariant I1). An endpoint that anyone may call counts on the address even when the request
/// carries a valid token: counted on the token's holder, an attacker would attach a token of an
/// account of their own to each guess at someone else's password, and every account they opened
/// would be a fresh bucket.
/// </para>
/// <para>
/// The one exception is the owner's (OI-326 PR D, deviation row 483): on the five
/// <see cref="RateLimitIdentity.Endpoints"/>, where nothing can be guessed, the person a verified
/// rate-limit identity cookie names counts on themselves, never the holder of a bearer token. Its
/// cost is Q1's: the owner of many accounts sends more from one address there.
/// </para>
/// </remarks>
public sealed class RateLimitSubject
{
    /// <summary>The JWT claim that names the person, by its JWT name: claims are not mapped here.</summary>
    public const string SubjectClaim = "sub";

    private readonly string _key;
    private readonly string? _wideKey;

    private RateLimitSubject(string key, string? wideKey)
    {
        _key = key;
        _wideKey = wideKey;
    }

    /// <summary>Counted on <paramref name="address"/>, and on its /48 when it has one.</summary>
    public static RateLimitSubject Address(RateLimitAddress address) =>
        new($"ip:{address.Network}", address.WideNetwork is { } wide ? $"ip48:{wide}" : null);

    /// <summary>
    /// Counted on the person <paramref name="subject"/> names, which the caller has verified: the
    /// <see cref="SubjectClaim"/> of a verified principal, or the account whose secret a sign-in
    /// proved (OI-326 B1).
    /// </summary>
    public static RateLimitSubject Person(string subject) => new($"sub:{subject}", null);

    /// <summary>
    /// Counted on the signed-in person when the endpoint requires one and the request proved it;
    /// on <paramref name="address"/> otherwise.
    /// </summary>
    /// <remarks>
    /// The person is the <see cref="SubjectClaim"/> of the principal that authentication verified
    /// before the limiter (<see cref="IAuthenticateResultFeature"/>), so a token that failed, or
    /// that no scheme ran on, is never read. The endpoint requires a person when it carries
    /// <see cref="IAuthorizeData"/> and no <see cref="IAllowAnonymous"/>, the rule authorization
    /// itself applies, and every scheme it names is the one that verified the request: an
    /// endpoint that authenticates with another scheme would refuse this principal anyway, so it
    /// is no identity there. An endpoint marked <see cref="RateLimitByNetworkAttribute"/> counts on
    /// the address even for a person.
    /// </remarks>
    /// <param name="context">The request, after authentication.</param>
    /// <param name="address">The client's network, the subject whenever no person is.</param>
    public static RateLimitSubject Caller(HttpContext context, RateLimitAddress address)
    {
        var endpoint = context.GetEndpoint();
        return endpoint is not null
            && context.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult is { Succeeded: true } verified
            && CountsPerson(endpoint, verified.Ticket!.AuthenticationScheme)
            && verified.Principal!.FindFirst(SubjectClaim)?.Value is { Length: > 0 } subject
            ? Person(subject)
            : Address(address);
    }

    /// <summary>
    /// Whether <paramref name="endpoint"/> counts a request on the person <paramref name="verifiedScheme"/>
    /// verified: it requires a person (<see cref="IAuthorizeData"/>, no <see cref="IAllowAnonymous"/>,
    /// and every scheme it names is that one), and it is not marked <see cref="RateLimitByNetworkAttribute"/>.
    /// The one rule <see cref="Caller"/> applies, and the one the gateway's list of endpoints counted on
    /// the network is held to (OI-326 PR C).
    /// </summary>
    public static bool CountsPerson(Endpoint endpoint, string verifiedScheme) =>
        RequiresPerson(endpoint, verifiedScheme)
        && endpoint.Metadata.GetMetadata<RateLimitByNetworkAttribute>() is null;

    /// <summary>This subject's key under <paramref name="prefix"/>.</summary>
    public string Key(string prefix) => prefix + _key;

    /// <summary>The key of this subject's /48 under <paramref name="prefix"/>; null when it has none.</summary>
    public string? WideKey(string prefix) => _wideKey is null ? null : prefix + _wideKey;

    /// <summary>
    /// This subject's fixed-window partition. An IPv6 network is also counted on its /48 in
    /// <paramref name="wide"/>, at <see cref="RateLimitWideLayer.Factor"/> times the permits of
    /// <paramref name="options"/>, and a request goes on only when both have room. Every other
    /// subject is the one window it always was.
    /// </summary>
    /// <param name="prefix">The key's prefix, the settings version first.</param>
    /// <param name="wide">The host's /48 layer.</param>
    /// <param name="scope">The policy whose /48 buckets these are: no two policies share one.</param>
    /// <param name="options">The policy's window, read when a window opens.</param>
    public RateLimitPartition<string> FixedWindow(
        string prefix,
        RateLimitWideLayer wide,
        string scope,
        Func<FixedWindowRateLimiterOptions> options)
    {
        var key = Key(prefix);
        return WideKey(prefix) is { } wideKey
            ? RateLimitPartition.Get(key, _ => new LayeredFixedWindowLimiter(options, wide, new WideBucket($"{scope}|{wideKey}", options)))
            : RateLimitPartition.GetFixedWindowLimiter(key, _ => options());
    }

    private static bool RequiresPerson(Endpoint endpoint, string verifiedScheme)
    {
        if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            return false;
        }

        var authorize = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
        return authorize.Count > 0
            && authorize.All(data => string.IsNullOrWhiteSpace(data.AuthenticationSchemes)
                || data.AuthenticationSchemes
                    .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .All(scheme => string.Equals(scheme, verifiedScheme, StringComparison.Ordinal)));
    }
}

/// <summary>
/// Marks a signed-in action that counts on the network even for its signed-in person (OI-326):
/// one whose mail reaches an address other than the caller's own. That mail is what its bucket
/// bounds, and counted per person, one owner of many accounts would multiply it.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class RateLimitByNetworkAttribute : Attribute;

/// <summary>
/// The second IPv6 layer (Q5, OI-149): every bucket that counts an address also counts its /48,
/// at <see cref="Factor"/> times the bucket's own permits, in the same window.
/// </summary>
/// <remarks>
/// <para>
/// A /48 holds 65,536 networks of /64 and is handed out free, so a bucket per /64 alone leaves one
/// holder of a /48 that many buckets; behind this layer they share the permits of fifty. No layer
/// for IPv4: an IPv4 address is already one bucket.
/// </para>
/// <para>
/// Shared by the limiters of its owner (a host's rate limiter, or one allowance of its own); each
/// policy names its own scope, so no two policies share a /48 bucket. A /48 bucket takes its
/// permits from the policy's window when the bucket is created; the settings version in its key
/// is what makes a saved change apply, through a fresh bucket. There is no setting of its own.
/// No queue: the layer exists to refuse many networks at once, and holding their requests would
/// help none of them.
/// </para>
/// </remarks>
public sealed class RateLimitWideLayer : IDisposable
{
    /// <summary>How many times a bucket's permits its /48 holds.</summary>
    public const int Factor = 50;

    /// <summary>
    /// The metadata a refusal by this layer carries, so a log can name the layer. Public so that an
    /// allowance of its own, refused on its /48, names the layer the same way (OI-326 B1).
    /// </summary>
    public const string RefusalMetadata = "RATE_LIMIT_WIDE_LAYER";

    /// <summary>The permits of the /48 of a bucket that holds <paramref name="permitLimit"/>.</summary>
    public static int PermitsFor(int permitLimit) => (int)Math.Min((long)permitLimit * Factor, int.MaxValue);

    /// <summary>
    /// Whether <paramref name="lease"/> is a refusal by a /48 bucket, rather than by the network's
    /// own: a neighbour's traffic, not the client's own, may have spent it.
    /// </summary>
    public static bool Refused(RateLimitLease lease) => lease.TryGetMetadata(RefusalMetadata, out _);

    private readonly Lazy<PartitionedRateLimiter<WideBucket>> _buckets = new(() =>
        PartitionedRateLimiter.Create<WideBucket, string>(bucket =>
            RateLimitPartition.GetFixedWindowLimiter(bucket.Key, _ => Widen(bucket.Options()))));

    internal RateLimitLease AttemptAcquire(WideBucket bucket, int permitCount) =>
        _buckets.Value.AttemptAcquire(bucket, permitCount);

    internal long Available(WideBucket bucket) =>
        _buckets.Value.GetStatistics(bucket)?.CurrentAvailablePermits ?? long.MaxValue;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_buckets.IsValueCreated)
        {
            _buckets.Value.Dispose();
        }
    }

    private static FixedWindowRateLimiterOptions Widen(FixedWindowRateLimiterOptions options) => new()
    {
        PermitLimit = PermitsFor(options.PermitLimit),
        Window = options.Window,
        QueueLimit = 0
    };
}

/// <summary>One /48 bucket: its key, and the policy window its permits are drawn from.</summary>
internal readonly record struct WideBucket(string Key, Func<FixedWindowRateLimiterOptions> Options);

/// <summary>
/// One IPv6 /64's fixed window in front of its /48's: a request goes on only when both have room.
/// </summary>
/// <remarks>
/// <para>
/// Only the /64 spends first, so a request it refuses never spends the /48: one /64 cannot empty
/// the /48 its neighbours share by sending more than its own share. (A layer held by the host's
/// global limiter would be asked before the endpoint's own bucket, and would.)
/// </para>
/// <para>
/// Before that, the /48 is asked whether it has room, without spending anything. A request it
/// would refuse is refused there and spends nothing from its /64. This matters because the
/// framework asks a limiter twice when its first answer is a refusal, so a /64 permit taken
/// before each refusal would be spent twice, and a network under a /48 that others filled would
/// stay refused after the /48 recovered. Only a /48 that fills after the question costs the /64:
/// between the question and the spending, one permit; or while the request waits in the /64's
/// queue, where a bucket has one, the permit of the next window it was granted: up to the queue's
/// size per window while the /48 stays full. Fixed-window permits are never given back.
/// </para>
/// <para>
/// Replenished by the partitioned limiter that holds it, as the framework's own fixed windows are,
/// so a partition carries no timer of its own; disposing it disposes its window.
/// </para>
/// </remarks>
internal sealed class LayeredFixedWindowLimiter : ReplenishingRateLimiter
{
    private readonly FixedWindowRateLimiter _own;
    private readonly RateLimitWideLayer _wide;
    private readonly WideBucket _bucket;

    public LayeredFixedWindowLimiter(Func<FixedWindowRateLimiterOptions> options, RateLimitWideLayer wide, WideBucket bucket)
    {
        var own = options();
        _own = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = own.PermitLimit,
            Window = own.Window,
            QueueLimit = own.QueueLimit,
            QueueProcessingOrder = own.QueueProcessingOrder,
            AutoReplenishment = false
        });
        _wide = wide;
        _bucket = bucket;
    }

    public override TimeSpan? IdleDuration => _own.IdleDuration;

    public override bool IsAutoReplenishing => false;

    public override TimeSpan ReplenishmentPeriod => _own.ReplenishmentPeriod;

    public override bool TryReplenish() => _own.TryReplenish();

    /// <summary>The /64's figures, with the permits either layer still has: none when either has none.</summary>
    public override RateLimiterStatistics? GetStatistics()
    {
        var own = _own.GetStatistics();
        return own is null
            ? null
            : new RateLimiterStatistics
            {
                CurrentAvailablePermits = Math.Min(own.CurrentAvailablePermits, _wide.Available(_bucket)),
                CurrentQueuedCount = own.CurrentQueuedCount,
                TotalFailedLeases = own.TotalFailedLeases,
                TotalSuccessfulLeases = own.TotalSuccessfulLeases
            };
    }

    protected override RateLimitLease AttemptAcquireCore(int permitCount)
    {
        if (RefusalOfAFullWide() is { } refused)
        {
            return refused;
        }

        var own = _own.AttemptAcquire(permitCount);
        return own.IsAcquired ? ThroughWide(own, permitCount) : own;
    }

    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken)
    {
        if (RefusalOfAFullWide() is { } refused)
        {
            return refused;
        }

        var own = await _own.AcquireAsync(permitCount, cancellationToken).ConfigureAwait(false);
        return own.IsAcquired ? ThroughWide(own, permitCount) : own;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _own.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override ValueTask DisposeAsyncCore() => _own.DisposeAsync();

    /// <summary>
    /// The /48's refusal, with its wait, when it has no room; null when it has. Asked for no
    /// permit, so it spends nothing.
    /// </summary>
    private RateLimitLease? RefusalOfAFullWide()
    {
        var probe = _wide.AttemptAcquire(_bucket, 0);
        if (!probe.IsAcquired)
        {
            return new WideRefusal(probe);
        }

        probe.Dispose();
        return null;
    }

    /// <summary>
    /// The /48's answer for a request the /64 let through: both leases, or the /48's refusal, which
    /// carries the /48's own wait and names the layer.
    /// </summary>
    private RateLimitLease ThroughWide(RateLimitLease own, int permitCount)
    {
        RateLimitLease wide;
        try
        {
            wide = _wide.AttemptAcquire(_bucket, permitCount);
        }
        catch
        {
            own.Dispose();
            throw;
        }

        if (wide.IsAcquired)
        {
            return new BothLeases(own, wide);
        }

        own.Dispose();
        return new WideRefusal(wide);
    }

    /// <summary>A /48's refusal: its own wait, and the metadata that names the layer.</summary>
    private sealed class WideRefusal(RateLimitLease refusal) : RateLimitLease
    {
        public override bool IsAcquired => false;

        public override IEnumerable<string> MetadataNames => refusal.MetadataNames.Append(RateLimitWideLayer.RefusalMetadata);

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            if (metadataName == RateLimitWideLayer.RefusalMetadata)
            {
                metadata = "/48";
                return true;
            }

            return refusal.TryGetMetadata(metadataName, out metadata);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                refusal.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class BothLeases(RateLimitLease own, RateLimitLease wide) : RateLimitLease
    {
        public override bool IsAcquired => true;

        public override IEnumerable<string> MetadataNames => own.MetadataNames.Concat(wide.MetadataNames).Distinct();

        public override bool TryGetMetadata(string metadataName, out object? metadata) =>
            own.TryGetMetadata(metadataName, out metadata) || wide.TryGetMetadata(metadataName, out metadata);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                own.Dispose();
                wide.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
