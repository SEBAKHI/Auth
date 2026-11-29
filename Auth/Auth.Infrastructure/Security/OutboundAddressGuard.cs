using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace Auth.Infrastructure.Security;

/// <summary>
/// Decides, at connect time, whether this server may open a connection to an address an
/// administrator registered (OI-155 PR B2; shared with the outbound webhooks of S29). It resolves
/// the host, checks every address the answer holds, and connects only to an address it checked,
/// so a DNS answer that changes between validation and connection is caught where it matters:
/// a host that resolved to a public address when it was saved and to a cloud metadata address now
/// is refused.
/// </summary>
/// <remarks>
/// <para>
/// Refused always: "this network" and the unspecified addresses, link-local (where cloud metadata
/// services answer, <c>169.254.169.254</c>), carrier-grade NAT, the IETF protocol assignments,
/// benchmarking and documentation ranges, multicast, the reserved block and broadcast, the
/// IPv4-compatible, IPv4-translated (<c>::ffff:0:0:0/96</c>, RFC 6890) and discard IPv6 blocks,
/// NAT64, 6to4 and Teredo. Loopback only when
/// <c>allowLoopback</c> (the Development environment). The private ranges (RFC 1918 and
/// <c>fc00::/7</c>) only when <c>allowPrivateNetworks</c>: an application's backend often lives
/// on one, so back-channel logout allows them, and the webhooks of S29 will not.
/// </para>
/// <para>
/// An IPv4-mapped IPv6 address (<c>::ffff:a.b.c.d</c>) is judged, and connected to, as the IPv4
/// address it carries, so <c>::ffff:169.254.169.254</c> is the metadata address it names.
/// </para>
/// </remarks>
public sealed class OutboundAddressGuard
{
    private static readonly AddressRange[] AlwaysRefused =
    [
        AddressRange.Parse("0.0.0.0/8"),
        AddressRange.Parse("100.64.0.0/10"),
        AddressRange.Parse("169.254.0.0/16"),
        AddressRange.Parse("192.0.0.0/24"),
        AddressRange.Parse("192.0.2.0/24"),
        AddressRange.Parse("198.18.0.0/15"),
        AddressRange.Parse("198.51.100.0/24"),
        AddressRange.Parse("203.0.113.0/24"),
        AddressRange.Parse("224.0.0.0/4"),
        AddressRange.Parse("240.0.0.0/4"),
        AddressRange.Parse("::/96"),
        // (the IPv4-translated block, removed by the break)
        AddressRange.Parse("100::/64"),
        AddressRange.Parse("64:ff9b::/96"),
        AddressRange.Parse("64:ff9b:1::/48"),
        AddressRange.Parse("2001::/23"),
        AddressRange.Parse("2001:db8::/32"),
        AddressRange.Parse("2002::/16"),
        AddressRange.Parse("fe80::/10"),
        AddressRange.Parse("fec0::/10"),
        AddressRange.Parse("ff00::/8"),
    ];

    private static readonly AddressRange[] Loopback =
    [
        AddressRange.Parse("127.0.0.0/8"),
        AddressRange.Parse("::1/128"),
    ];

    private static readonly AddressRange[] PrivateNetworks =
    [
        AddressRange.Parse("10.0.0.0/8"),
        AddressRange.Parse("172.16.0.0/12"),
        AddressRange.Parse("192.168.0.0/16"),
        AddressRange.Parse("fc00::/7"),
    ];

    private readonly bool _allowPrivateNetworks;
    private readonly bool _allowLoopback;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;

    /// <param name="allowPrivateNetworks">Whether the RFC 1918 ranges and <c>fc00::/7</c> may be reached.</param>
    /// <param name="allowLoopback">Whether this machine may be reached: the Development environment only.</param>
    /// <param name="resolve">The host lookup; the system resolver unless a test supplies its own.</param>
    public OutboundAddressGuard(
        bool allowPrivateNetworks,
        bool allowLoopback,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        _allowPrivateNetworks = allowPrivateNetworks;
        _allowLoopback = allowLoopback;
        _resolve = resolve ?? Dns.GetHostAddressesAsync;
    }

    /// <summary>Whether a connection to <paramref name="address"/> may be opened.</summary>
    public bool IsAllowed(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var judged = Unwrap(address);

        // Loopback before the IPv4-compatible block, which also holds ::1.
        if (Loopback.Any(range => range.Contains(judged)))
        {
            return _allowLoopback;
        }

        if (AlwaysRefused.Any(range => range.Contains(judged)))
        {
            return false;
        }

        if (PrivateNetworks.Any(range => range.Contains(judged)))
        {
            return _allowPrivateNetworks;
        }

        return true;
    }

    /// <summary>
    /// The <see cref="SocketsHttpHandler.ConnectCallback"/>: every address the host resolves to is
    /// checked first, and one refused address refuses the host; then the checked addresses are
    /// tried in order. A refusal is an <see cref="OutboundAddressRefusedException"/>, which the
    /// handler reports inside an <see cref="HttpRequestException"/>.
    /// </summary>
    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var host = context.DnsEndPoint.Host;
        var addresses = await ResolveAsync(host, cancellationToken);

        if (addresses.Length == 0)
        {
            throw new OutboundAddressRefusedException(host, null);
        }

        foreach (var address in addresses)
        {
            if (!IsAllowed(address))
            {
                throw new OutboundAddressRefusedException(host, address);
            }
        }

        Exception? lastFailure = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                socket.Dispose();
                lastFailure = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw lastFailure!;
    }

    private async Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        var literal = host.StartsWith('[') && host.EndsWith(']') ? host[1..^1] : host;
        if (IPAddress.TryParse(literal, out var parsed))
        {
            return [Unwrap(parsed)];
        }

        var resolved = await _resolve(host, cancellationToken);
        return [.. resolved.Select(Unwrap).Distinct()];
    }

    private static IPAddress Unwrap(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    /// <summary>One CIDR block, IPv4 or IPv6.</summary>
    private readonly record struct AddressRange(byte[] Network, int PrefixLength, AddressFamily Family)
    {
        public static AddressRange Parse(string cidr)
        {
            var slash = cidr.IndexOf('/');
            var network = IPAddress.Parse(cidr[..slash]);
            return new AddressRange(network.GetAddressBytes(), int.Parse(cidr[(slash + 1)..]), network.AddressFamily);
        }

        public bool Contains(IPAddress address)
        {
            if (address.AddressFamily != Family)
            {
                return false;
            }

            var bytes = address.GetAddressBytes();
            var whole = PrefixLength / 8;
            for (var i = 0; i < whole; i++)
            {
                if (bytes[i] != Network[i])
                {
                    return false;
                }
            }

            var rest = PrefixLength % 8;
            if (rest == 0)
            {
                return true;
            }

            var mask = (byte)(0xFF << (8 - rest));
            return (bytes[whole] & mask) == (Network[whole] & mask);
        }
    }
}

/// <summary>
/// A connection the <see cref="OutboundAddressGuard"/> refused: the host resolved to an address
/// this server must not reach, or to none.
/// </summary>
public sealed class OutboundAddressRefusedException : IOException
{
    public OutboundAddressRefusedException(string host, IPAddress? address)
        : base(address is null
            ? $"The host '{host}' resolved to no address."
            : $"The host '{host}' resolved to {address}, an address this server does not connect to.")
    {
        Host = host;
        Address = address;
    }

    /// <summary>The host the request named.</summary>
    public string Host { get; }

    /// <summary>The refused address; null when the host resolved to none.</summary>
    public IPAddress? Address { get; }
}
