using System.Net;
using Auth.Shared.Http;
using Microsoft.AspNetCore.Http;

namespace API_Gateway.Forwarding;

/// <summary>Why the client a known proxy named was not believed: the reasons <c>edge.proxy-client-unread</c> counts.</summary>
public enum EdgeClientUnread
{
    /// <summary>The request carries no <see cref="EdgeProof.HeaderName"/>.</summary>
    ProofMissing,

    /// <summary>The proof is there more than once, or does not hold the secret.</summary>
    ProofWrong,

    /// <summary>The proxy's client header is missing.</summary>
    HeaderMissing,

    /// <summary>Its last entry is not one address, or is longer than an address can be.</summary>
    HeaderUnreadable,

    /// <summary>The named client is inside the proxy's own networks.</summary>
    ClientInsideKnownNetworks,

    /// <summary>The named client is in a range no client has (loopback, "this network", multicast, reserved).</summary>
    ClientReserved,
}

/// <summary>
/// What a request from a known proxy says about its client (<see cref="EdgeClientResolver"/>): the client when it is
/// believed, the proxy's own address, or why the client was not believed.
/// </summary>
/// <param name="Proxy">The connection's address when it is one of the known networks, else null.</param>
/// <param name="Client">The client the proxy named, when it is believed.</param>
/// <param name="Unread">Why it was not, when it was not.</param>
/// <param name="ProvenFromOutside">
/// For a request that carries the valid proof from a connection outside the known networks, that connection's
/// network (/24 or /48): never believed, and counted on its own (review of #234). Only a holder of the secret sends
/// it, so either the networks miss one of the proxy's ranges or the secret has leaked.
/// </param>
public readonly record struct EdgeClientReading(
    IPAddress? Proxy, IPAddress? Client, EdgeClientUnread? Unread, IPNetwork? ProvenFromOutside = null);

/// <summary>
/// Under <see cref="EdgeTrustMode.TrustedProxies"/>, decides whether to believe the client a known proxy names
/// (OI-332 PR 2, IP6 and R2-23; moved out of <see cref="EdgeTrustSettings"/>, which stays a value). A connection from
/// one of <see cref="EdgeTrustSettings.KnownNetworks"/> is a known proxy. Its client is believed only when the
/// request carries the proof once, holding the secret (a CDN's ranges are shared by all its customers), and the
/// header's last entry is one address, outside the proxy's networks and outside the ranges no client has. Every
/// other request keeps its connection's address; one with the valid proof from outside the known networks is also
/// reported (review of #234).
/// </summary>
public sealed class EdgeClientResolver(EdgeTrustSettings settings)
{
    // Ranges no client is named from: "this network", loopback, multicast, the reserved block (where one CDN's
    // Pseudo IPv4 addresses sit), IPv6's unspecified, loopback and multicast, and the IPv6 forms whose addresses only
    // stand for an IPv4 one (review of #234). Matched on the client mapped to IPv4 where it is mapped: ff00::/8 does
    // not contain ::ffff:224.0.0.1, while 224.0.0.0/4 does.
    private static readonly IPNetwork[] ReservedRanges =
    [
        IPNetwork.Parse("0.0.0.0/8"),
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("224.0.0.0/4"),
        IPNetwork.Parse("240.0.0.0/4"),
        IPNetwork.Parse("::/128"),
        IPNetwork.Parse("::1/128"),
        IPNetwork.Parse("ff00::/8"),
        .. IPv4CarryingRanges.NeverAClient,
    ];

    /// <summary>What the request says about its client; nothing under <see cref="EdgeTrustMode.None"/> or from any other connection.</summary>
    public EdgeClientReading Read(HttpContext context)
    {
        if (settings.Mode != EdgeTrustMode.TrustedProxies
            || settings.Proof is not { } proof
            || context.Connection.RemoteIpAddress is not { } socket)
        {
            return default;
        }

        var proxy = socket.IsIPv4MappedToIPv6 ? socket.MapToIPv4() : socket;
        var proofs = context.Request.Headers[EdgeProof.HeaderName];
        if (!settings.KnownNetworks.Any(network => network.Contains(proxy)))
        {
            // Never believed; but only a holder of the secret sends the valid proof, so the networks miss one of the
            // proxy's ranges, or the secret has leaked (review of #234). Any other request from outside is a client.
            return proof.IsCarriedBy(proofs)
                ? new EdgeClientReading(null, null, null, NetworkOf(proxy))
                : default;
        }

        if (proofs.Count == 0)
        {
            return Unread(proxy, EdgeClientUnread.ProofMissing);
        }

        if (!proof.IsCarriedBy(proofs))
        {
            return Unread(proxy, EdgeClientUnread.ProofWrong);
        }

        var values = context.Request.Headers[settings.ClientIpHeaderName];
        if (values.Count == 0)
        {
            return Unread(proxy, EdgeClientUnread.HeaderMissing);
        }

        if (LastEntry(values[values.Count - 1]) is not { } entry
            || !ClientAddressText.TryReadCanonical(entry, out var client))
        {
            return Unread(proxy, EdgeClientUnread.HeaderUnreadable);
        }

        var named = client.IsIPv4MappedToIPv6 ? client.MapToIPv4() : client;
        if (ReservedRanges.Any(range => range.Contains(named)))
        {
            return Unread(proxy, EdgeClientUnread.ClientReserved);
        }

        if (settings.KnownNetworks.Any(network => network.Contains(named)))
        {
            return Unread(proxy, EdgeClientUnread.ClientInsideKnownNetworks);
        }

        return new EdgeClientReading(proxy, client, null);
    }

    // The last entry alone, found from the end of the value without splitting the whole header, and refused when
    // longer than an address can be read from, before a string of it is made (review of #234).
    private static string? LastEntry(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var span = value.AsSpan();
        var comma = span.LastIndexOf(',');
        var entry = (comma < 0 ? span : span[(comma + 1)..]).Trim();
        return entry.Length is 0 or > ClientAddressText.MaxInputLength ? null : entry.ToString();
    }

    // The connection's network for the report: its /24, or its /48, so the line names where to look, not one host.
    private static IPNetwork NetworkOf(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        var prefix = bytes.Length == 4 ? 24 : 48;
        for (var index = prefix / 8; index < bytes.Length; index++)
        {
            bytes[index] = 0;
        }

        return new IPNetwork(new IPAddress(bytes), prefix);
    }

    private static EdgeClientReading Unread(IPAddress proxy, EdgeClientUnread reason) => new(proxy, null, reason);
}
