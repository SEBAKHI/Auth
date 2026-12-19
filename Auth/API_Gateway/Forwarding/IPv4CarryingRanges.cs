using System.Net;

namespace API_Gateway.Forwarding;

/// <summary>
/// The IPv6 ranges that carry IPv4 addresses, one list for both of their readers (review of #234):
/// <see cref="EdgeTrustSettings"/> refuses a known network that overlaps any of them, since it would believe IPv4
/// clients by the million as a proxy; <see cref="EdgeClientResolver"/> never believes a client named in one whose
/// addresses only stand for an IPv4 one, the form a proxy would never name a visitor in.
/// </summary>
/// <remarks>
/// The IPv4-mapped form (<c>::ffff:0:0/96</c>) is not here: a peer and a client are mapped to IPv4 before they are
/// matched, and a network written in that form is refused on its own. On .NET 10.0.15 an IPv6 network answers true
/// for <c>::ffff:0:0</c>, the base of the mapped range (<c>2001:db8::/32</c> contains it), while other mapped
/// addresses, such as <c>::ffff:198.51.100.20</c>, are not contained, so an overlap test against the mapped range
/// would refuse ordinary IPv6 networks.
/// </remarks>
public static class IPv4CarryingRanges
{
    /// <summary>One range: its name, its network, and whether real clients have addresses of their own in it.</summary>
    public sealed record Range(string Name, IPNetwork Network, bool ClientsHaveAddressesInIt);

    /// <summary>Every range: no known network may overlap one.</summary>
    public static IReadOnlyList<Range> All { get; } =
    [
        new("NAT64", IPNetwork.Parse("64:ff9b::/96"), ClientsHaveAddressesInIt: false),
        new("local NAT64", IPNetwork.Parse("64:ff9b:1::/48"), ClientsHaveAddressesInIt: false),
        // A Teredo or 6to4 address is a client's own, built from its IPv4 address: a proxy may name one.
        new("Teredo", IPNetwork.Parse("2001::/32"), ClientsHaveAddressesInIt: true),
        new("6to4", IPNetwork.Parse("2002::/16"), ClientsHaveAddressesInIt: true),
        new("SIIT", IPNetwork.Parse("::ffff:0:0:0/96"), ClientsHaveAddressesInIt: false),
        new("the IPv4-compatible form", IPNetwork.Parse("::/96"), ClientsHaveAddressesInIt: false),
    ];

    /// <summary>The ranges no client is named in: their addresses only stand for an IPv4 one.</summary>
    public static IReadOnlyList<IPNetwork> NeverAClient { get; } =
        All.Where(range => !range.ClientsHaveAddressesInIt).Select(range => range.Network).ToList();
}
