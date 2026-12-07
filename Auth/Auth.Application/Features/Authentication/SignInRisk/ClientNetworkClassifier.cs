using System.Net;
using System.Net.Sockets;
using Auth.Domain.Enums;

namespace Auth.Application.Features.Authentication.SignInRisk;

/// <summary>
/// Decides which client addresses may be compared with the account's history (S25, AD2): a
/// public address the gateway stated. Everything else is unknown, never "new" and never
/// "known".
/// </summary>
/// <remarks>
/// <para>
/// IPv4-mapped IPv6 addresses (<c>::ffff:10.0.0.1</c>) are read as the IPv4 address they
/// carry first, so a private address cannot pass as a public IPv6 one.
/// </para>
/// <para>
/// Not public: the unspecified and "this network" ranges (<c>0.0.0.0/8</c>, <c>::</c>),
/// loopback (<c>127.0.0.0/8</c>, <c>::1</c>), the private networks of RFC 1918
/// (<c>10/8</c>, <c>172.16/12</c>, <c>192.168/16</c>), shared carrier-grade NAT space
/// (<c>100.64.0.0/10</c>, RFC 6598), link-local (<c>169.254/16</c>, <c>fe80::/10</c>),
/// unique local IPv6 (<c>fc00::/7</c>), multicast (<c>224.0.0.0/4</c>, <c>ff00::/8</c>) and the
/// reserved and broadcast range (<c>240.0.0.0/4</c>). Such an address names a network
/// only inside one building or one provider, so a comparison of it says nothing.
/// </para>
/// </remarks>
public static class ClientNetworkClassifier
{
    /// <summary>
    /// The address of this sign-in as a comparable public address, or null: when the address
    /// was not stated by the gateway, does not parse, or is not public.
    /// </summary>
    public static IPAddress? ComparableAddress(string? address, ClientAddressProvenance provenance) =>
        provenance == ClientAddressProvenance.Gateway ? PublicAddress(address) : null;

    /// <summary>
    /// A stored address as a public address, or null when it does not parse or is not public.
    /// Stored rows hold up to 45 characters of whatever the request carried, so anything is
    /// possible here, and nothing that fails is an error.
    /// </summary>
    public static IPAddress? PublicAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || !IPAddress.TryParse(address.Trim(), out var parsed))
        {
            return null;
        }

        if (parsed.IsIPv4MappedToIPv6)
        {
            parsed = parsed.MapToIPv4();
        }

        return IsPublic(parsed) ? parsed : null;
    }

    /// <summary>Whether <paramref name="address"/> (already normalised) is a public address.</summary>
    public static bool IsPublic(IPAddress address) => address.AddressFamily switch
    {
        AddressFamily.InterNetwork => IsPublicV4(address.GetAddressBytes()),
        AddressFamily.InterNetworkV6 => IsPublicV6(address),
        _ => false,
    };

    private static bool IsPublicV4(byte[] b) => !(
        b[0] == 0                                        // 0.0.0.0/8, "this network"
        || b[0] == 10                                    // 10.0.0.0/8, RFC 1918
        || b[0] == 127                                   // 127.0.0.0/8, loopback
        || (b[0] == 100 && (b[1] & 0xC0) == 64)          // 100.64.0.0/10, RFC 6598
        || (b[0] == 169 && b[1] == 254)                  // 169.254.0.0/16, link-local
        || (b[0] == 172 && (b[1] & 0xF0) == 16)          // 172.16.0.0/12, RFC 1918
        || (b[0] == 192 && b[1] == 168)                  // 192.168.0.0/16, RFC 1918
        || b[0] >= 224);                                 // 224/4 multicast, 240/4 reserved, broadcast

    private static bool IsPublicV6(IPAddress address)
    {
        if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback))
        {
            return false;
        }

        var b = address.GetAddressBytes();
        return !(
            (b[0] & 0xFE) == 0xFC                        // fc00::/7, unique local
            || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80)   // fe80::/10, link-local
            || b[0] == 0xFF);                            // ff00::/8, multicast
    }
}
