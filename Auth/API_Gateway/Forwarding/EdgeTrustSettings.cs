using System.Net;
using System.Net.Sockets;
using Auth.Shared.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace API_Gateway.Forwarding;

/// <summary>Whether the API Gateway believes a proxy in front of it about the client (OI-332 PR 2, IP6).</summary>
public enum EdgeTrustMode
{
    /// <summary>The default: this gateway is the edge, and the client is its connection's peer.</summary>
    None = 0,

    /// <summary>A proxy or CDN in <see cref="EdgeTrustSettings.KnownNetworks"/> stands in front and names the client.</summary>
    TrustedProxies = 1,
}

/// <summary>The header a trusted proxy names the client in.</summary>
public enum EdgeClientIpHeader
{
    /// <summary><c>X-Forwarded-For</c>, the last entry of which the proxy appended.</summary>
    XForwardedFor = 0,

    /// <summary><c>CF-Connecting-IP</c>, which a CDN of that kind sets to one address.</summary>
    CfConnectingIp = 1,
}

/// <summary>
/// The gateway's <c>EdgeTrust</c> section (OI-332 PR 2, IP6), read once at startup into this fixed copy.
/// </summary>
/// <remarks>
/// <para>
/// It lives in the gateway's settings file alone: the console never saves it and no database holds it, so
/// trusting a proxy is decided where the gateway runs. Without the section the gateway trusts no proxy.
/// </para>
/// <para>
/// Under <see cref="EdgeTrustMode.TrustedProxies"/>, a request whose connection comes from one of
/// <see cref="KnownNetworks"/> has its client read from the last entry of <see cref="ClientIpHeaderName"/>, the
/// one that proxy wrote (<see cref="ForwardLimit"/> is 1). Every other request keeps its connection's address.
/// Every setting outside these rules refuses the start, so a typo never leaves the gateway believing nobody
/// it should, or anybody.
/// </para>
/// </remarks>
public sealed class EdgeTrustSettings
{
    /// <summary>The section's name in the gateway's settings file.</summary>
    public const string SectionName = "EdgeTrust";

    /// <summary>How many proxies back the gateway reads: the one in front of it, alone.</summary>
    public const int ForwardLimit = 1;

    // A network wider than these would trust most of the internet's addresses as a proxy.
    private const int ShortestIPv4Prefix = 16;
    private const int ShortestIPv6Prefix = 32;

    private static readonly string[] Settings = ["Mode", "KnownNetworks", "ClientIpHeader", "ForwardLimit"];

    // IPv6 ranges that carry the IPv4 internet (NAT64, Teredo, 6to4, the IPv4-compatible form): a network that
    // overlaps one would believe IPv4 clients by the million as a proxy (review of #234). The IPv4-mapped form is
    // refused on its own, before these: IPNetwork.Contains answers true for an IPv4-mapped address on .NET 10
    // whatever the IPv6 network, so it is never asked about one (a peer is matched as IPv4).
    private static readonly IPNetwork[] IPv4CarryingRanges =
    [
        IPNetwork.Parse("64:ff9b::/96"),
        IPNetwork.Parse("64:ff9b:1::/48"),
        IPNetwork.Parse("2001::/32"),
        IPNetwork.Parse("2002::/16"),
        IPNetwork.Parse("::/96"),
    ];

    private EdgeTrustSettings(EdgeTrustMode mode, IReadOnlyList<IPNetwork> knownNetworks, EdgeClientIpHeader clientIpHeader)
    {
        Mode = mode;
        KnownNetworks = knownNetworks;
        ClientIpHeader = clientIpHeader;
    }

    /// <summary>The trust a gateway has with no <c>EdgeTrust</c> section: none.</summary>
    public static EdgeTrustSettings Default { get; } = new(EdgeTrustMode.None, [], EdgeClientIpHeader.XForwardedFor);

    /// <summary>Whether a proxy in front is believed.</summary>
    public EdgeTrustMode Mode { get; }

    /// <summary>The networks a believed proxy connects from; empty under <see cref="EdgeTrustMode.None"/>.</summary>
    public IReadOnlyList<IPNetwork> KnownNetworks { get; }

    /// <summary>The header a believed proxy names the client in.</summary>
    public EdgeClientIpHeader ClientIpHeader { get; }

    /// <summary>The name of the header <see cref="ClientIpHeader"/> stands for.</summary>
    public string ClientIpHeaderName => ClientIpHeader switch
    {
        EdgeClientIpHeader.CfConnectingIp => "CF-Connecting-IP",
        _ => ForwardedForProof.CoveredHeaderName,
    };

    /// <summary>Reads and checks the section. Called once, in the "edge trust" startup step.</summary>
    /// <exception cref="InvalidOperationException">A setting outside the rules; the message names it.</exception>
    public static EdgeTrustSettings Read(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        if (!string.IsNullOrEmpty(section.Value))
        {
            throw Refusal($"{SectionName} is a section of settings ({string.Join(", ", Settings)}), not a value.");
        }

        foreach (var setting in section.GetChildren())
        {
            if (!setting.Key.StartsWith('_') && !Settings.Contains(setting.Key, StringComparer.OrdinalIgnoreCase))
            {
                throw Refusal($"{SectionName}:{setting.Key} is not one of its settings ({string.Join(", ", Settings)}).");
            }
        }

        var mode = ReadName(section, "Mode", EdgeTrustMode.None);
        var clientIpHeader = ReadName(section, "ClientIpHeader", EdgeClientIpHeader.XForwardedFor);

        var forwardLimit = section["ForwardLimit"];
        if (!string.IsNullOrWhiteSpace(forwardLimit) && forwardLimit.Trim() != "1")
        {
            throw Refusal($"{SectionName}:ForwardLimit must be {ForwardLimit}, or unset: the gateway reads only the entry " +
                          "the proxy in front of it wrote.");
        }

        var networks = section.GetSection("KnownNetworks");
        if (!string.IsNullOrEmpty(networks.Value))
        {
            throw Refusal($"{SectionName}:KnownNetworks is a list of networks, such as [\"203.0.113.0/24\"].");
        }

        var knownNetworks = networks.GetChildren().Select(ReadNetwork).ToList();
        if (mode == EdgeTrustMode.TrustedProxies && knownNetworks.Count == 0)
        {
            throw Refusal($"{SectionName}:Mode is TrustedProxies, but {SectionName}:KnownNetworks names no network. Name " +
                          "the networks the proxy in front of this gateway connects from, or set the mode back to None.");
        }

        return new EdgeTrustSettings(mode, knownNetworks, clientIpHeader);
    }

    /// <summary>
    /// The client a believed proxy names for this request, or null when the request keeps its connection's
    /// address: under <see cref="EdgeTrustMode.None"/>, from a connection outside <see cref="KnownNetworks"/>,
    /// or without a readable last entry.
    /// </summary>
    public IPAddress? ClientBehind(HttpContext context)
    {
        if (Mode != EdgeTrustMode.TrustedProxies || context.Connection.RemoteIpAddress is not { } socket)
        {
            return null;
        }

        var peer = socket.IsIPv4MappedToIPv6 ? socket.MapToIPv4() : socket;
        if (!KnownNetworks.Any(network => network.Contains(peer)))
        {
            return null;
        }

        var values = context.Request.Headers[ClientIpHeaderName];
        var lastEntry = values.Count == 0 ? null : values[values.Count - 1]?.Split(',')[^1];
        return ClientAddressText.TryReadCanonical(lastEntry, out var client) ? client : null;
    }

    private static TEnum ReadName<TEnum>(IConfigurationSection section, string key, TEnum unset)
        where TEnum : struct, Enum
    {
        var value = section[key]?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return unset;
        }

        var name = Enum.GetNames<TEnum>().FirstOrDefault(candidate => string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase));
        return name is not null
            ? Enum.Parse<TEnum>(name)
            : throw Refusal($"{SectionName}:{key} must be {string.Join(" or ", Enum.GetNames<TEnum>())}.");
    }

    private static IPNetwork ReadNetwork(IConfigurationSection entry)
    {
        var where = $"{SectionName}:KnownNetworks:{entry.Key}";
        var text = entry.Value?.Trim() ?? string.Empty;
        var slash = text.IndexOf('/');
        var writtenAddress = slash > 0 ? text[..slash].Trim() : string.Empty;

        // The parser masks an address written inside a network (198.51.100.10/24 reads as 198.51.100.0/24), and
        // it reads an IPv4 address in its legacy forms too, where a zero-padded octet is octal (198.051.100.0 is
        // read as another network). Either is more likely a mistake than a range: the written address must be the
        // network's own, and an IPv4 one in dotted decimal (review of #234).
        if (slash > 0 && IPNetwork.TryParse(text, out var mappedForm) && mappedForm.BaseAddress.IsIPv4MappedToIPv6)
        {
            throw Refusal($"{where} is written in the IPv4-mapped form (::ffff:0:0/96), which carries IPv4 addresses: " +
                          "name an IPv4 proxy's network in dotted decimal, such as 203.0.113.0/24.");
        }

        if (slash <= 0
            || !IPNetwork.TryParse(text, out var network)
            || !ClientAddressText.TryReadCanonical(writtenAddress, out var written)
            || !written.Equals(network.BaseAddress)
            || (network.BaseAddress.AddressFamily == AddressFamily.InterNetwork
                && writtenAddress != network.BaseAddress.ToString()))
        {
            throw Refusal($"{where} is not a network in CIDR notation, such as 203.0.113.0/24: the network's first " +
                          "address, then its prefix length.");
        }

        var shortest = network.BaseAddress.AddressFamily == AddressFamily.InterNetwork ? ShortestIPv4Prefix : ShortestIPv6Prefix;
        if (network.PrefixLength < shortest)
        {
            throw Refusal($"{where} is wider than /{shortest}, which would believe most addresses as a proxy. Name the " +
                          "proxy's own networks.");
        }

        foreach (var range in IPv4CarryingRanges)
        {
            if (range.Contains(network.BaseAddress) || network.Contains(range.BaseAddress))
            {
                throw Refusal($"{where} overlaps {range}, a range that carries IPv4 addresses (NAT64, Teredo, 6to4, or " +
                              "the IPv4-compatible form), which would believe IPv4 clients as a proxy. Name the " +
                              "proxy's own networks.");
            }
        }

        return network;
    }

    private static InvalidOperationException Refusal(string reason) =>
        new($"Refusing to start: {reason} Without the {SectionName} section the gateway trusts no proxy, and every " +
            "client is its connection's address.");
}
