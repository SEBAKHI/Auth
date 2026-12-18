using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using Dapper;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Where a sign-in attempt came from, as <c>LoginAttempts</c> stores and reads it (OI-326 PR E): the network
/// the rate limits count its address on, and that network's IPv6 /48. Both come from the one trusted client
/// address the attempt records (<c>IClientAddressResolver</c>, OI-332), so the per-source ceiling and the
/// familiar source group the addresses of one /64 as every limit does, and an IPv4 address written in IPv6
/// form is that IPv4 address.
/// </summary>
/// <remarks>
/// A row written before the two columns holds only its address, as the request stated it then: the canonical
/// text, an IPv4 address in its IPv6 form (<c>::ffff:203.0.113.7</c>), or either with a port
/// (<c>203.0.113.7:51234</c>, <c>[2001:db8::7]:443</c>). The transitional read (<see cref="LegacyMatch"/>)
/// counts such a row by its address in all those forms, so nobody familiar loses the exception and no
/// count starts again from zero because the stored form changed. SUNSET(OI-326) removes it 30 days after the
/// deploy, once no row of the lookback is left without its keys.
/// </remarks>
internal sealed class LoginAttemptSource
{
    /// <summary>
    /// The transitional read, one predicate over a <c>LoginAttempts</c> row: a row without its keys whose
    /// address is this source's, in one of the forms a row written before them holds. A port is one to five
    /// digits, as <see cref="ClientAddressText"/> reads one. Bound with the parameters of <see cref="With"/>.
    /// Removed by SUNSET(OI-326), 30 days after the deploy of PR E.
    /// </summary>
    internal const string LegacyMatch = @"([SourceKey] IS NULL AND (
                    [IpAddress] IN (@Address, @MappedAddress)
                    OR (LEFT([IpAddress], LEN(@PortPrefix)) = @PortPrefix
                        AND LEN([IpAddress]) BETWEEN LEN(@PortPrefix) + 1 AND LEN(@PortPrefix) + 5
                        AND SUBSTRING([IpAddress], LEN(@PortPrefix) + 1, 5) NOT LIKE N'%[^0-9]%')
                    OR (LEFT([IpAddress], LEN(@MappedPortPrefix)) = @MappedPortPrefix
                        AND LEN([IpAddress]) BETWEEN LEN(@MappedPortPrefix) + 1 AND LEN(@MappedPortPrefix) + 5
                        AND SUBSTRING([IpAddress], LEN(@MappedPortPrefix) + 1, 5) NOT LIKE N'%[^0-9]%')))";

    private static readonly LoginAttemptSource None = new(null, null, null, null, null, null);

    private LoginAttemptSource(
        string? key, string? wideKey, string? address, string? mappedAddress, string? portPrefix, string? mappedPortPrefix)
    {
        Key = key;
        WideKey = wideKey;
        Address = address;
        MappedAddress = mappedAddress;
        PortPrefix = portPrefix;
        MappedPortPrefix = mappedPortPrefix;
    }

    /// <summary>The network: an IPv4 address or an IPv6 /64, <c>unknown</c> for a text that states no address; null without an address.</summary>
    public string? Key { get; }

    /// <summary>The IPv6 /48; null for IPv4, for <c>unknown</c> and without an address.</summary>
    public string? WideKey { get; }

    /// <summary>The address as a row before the keys may hold it: canonical, or the text itself when it states no address.</summary>
    private string? Address { get; }

    /// <summary>An IPv4 address in its IPv6 form; null otherwise.</summary>
    private string? MappedAddress { get; }

    /// <summary>The address with the colon a port follows: <c>203.0.113.7:</c> or <c>[2001:db8::7]:</c>.</summary>
    private string? PortPrefix { get; }

    /// <summary>An IPv4 address in its IPv6 form, with the colon a port follows; null otherwise.</summary>
    private string? MappedPortPrefix { get; }

    /// <summary>The source of an attempt from <paramref name="ipAddress"/>; nothing for no address.</summary>
    public static LoginAttemptSource Of(string? ipAddress)
    {
        if (ipAddress is null)
        {
            return None;
        }

        var network = RateLimitAddress.Parse(ipAddress);
        if (!ClientAddressText.TryCanonicalize(ipAddress, out var canonical))
        {
            // Not an address: counted as the limits count it, and an older row by its text, as before.
            return new LoginAttemptSource(network.Network, network.WideNetwork, ipAddress, null, null, null);
        }

        // An IPv4 canonical text has no colon; an IPv6 one always has.
        return canonical.Contains(':')
            ? new LoginAttemptSource(network.Network, network.WideNetwork, canonical, null, $"[{canonical}]:", null)
            : new LoginAttemptSource(
                network.Network, network.WideNetwork, canonical, $"::ffff:{canonical}", $"{canonical}:", $"[::ffff:{canonical}]:");
    }

    /// <summary>
    /// A statement's own parameters, from <paramref name="statement"/>'s properties, with the two keys and the
    /// forms <see cref="LegacyMatch"/> reads, by their names there.
    /// </summary>
    public DynamicParameters With(object statement)
    {
        var parameters = new DynamicParameters(statement);
        parameters.Add("SourceKey", Key);
        parameters.Add("SourceWideKey", WideKey);
        parameters.Add("Address", Address);
        parameters.Add("MappedAddress", MappedAddress);
        parameters.Add("PortPrefix", PortPrefix);
        parameters.Add("MappedPortPrefix", MappedPortPrefix);
        return parameters;
    }
}
