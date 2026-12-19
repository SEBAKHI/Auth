using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace Auth.Shared.Http;

/// <summary>
/// A client address read from text, and written as the one canonical text every reader, every
/// limit and every stored row sees (OI-332, S15 IP3).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="TryParse"/> reads an address as a forwarded header or a socket states it:
/// <c>203.0.113.7</c>, <c>203.0.113.7:51234</c>, <c>2001:db8::7</c>, <c>[2001:db8::7]:443</c>,
/// <c>2001:db8::7%eth0</c>. The port and the zone are dropped. A port that is not one to five digits,
/// a zone on an IPv4 address, and any text <see cref="IPAddress"/> does not read are no address.
/// <c>RateLimitAddress.Parse</c> reads through this method, so every limit and the resolver read an address
/// by these rules alone; a guard keeps it the one reader (review of #232).
/// </para>
/// <para>
/// <see cref="TryCanonicalize"/> adds what a stored or counted address needs: the text is trimmed, and then
/// one longer than <see cref="MaxInputLength"/> characters, or holding a comma (a list, never one address), is
/// refused before it is read; an IPv4 address written in IPv6 form (<c>::ffff:203.0.113.7</c>) is the IPv4
/// address it carries; and the result is what <see cref="IPAddress.ToString()"/> writes. The zone is cut
/// before the text is read, so that is an address without a scope, which fits the 45 characters of every
/// column that stores an address. A text that is not an address is no address: never the empty string.
/// </para>
/// </remarks>
public static class ClientAddressText
{
    /// <summary>The longest text, once trimmed, read as an address; a longer one is refused unread.</summary>
    public const int MaxInputLength = 64;

    /// <summary>
    /// Reads <paramref name="text"/> as one address, its port and zone dropped. Not every accepted text is
    /// canonical: <see cref="IPAddress"/> also reads shorthand forms such as <c>203.1</c>, each as one address.
    /// </summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out IPAddress? address)
    {
        address = null;
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        if (value.StartsWith('['))
        {
            // [2001:db8::7]:443 or [2001:db8::7], and nothing else after the bracket.
            var close = value.IndexOf(']');
            if (close < 0 || !IsPortOrNothing(value.AsSpan(close + 1)))
            {
                return false;
            }

            value = value[1..close];
        }
        else
        {
            // One colon is an IPv4 address and its port; an IPv6 address has at least two.
            var colon = value.IndexOf(':');
            if (colon > 0 && value.IndexOf(':', colon + 1) < 0)
            {
                if (!IsPortOrNothing(value.AsSpan(colon)))
                {
                    return false;
                }

                value = value[..colon];
            }
        }

        // A zone names an IPv6 interface; an IPv4 address has none.
        var zone = value.IndexOf('%');
        if (zone >= 0)
        {
            if (!value.Contains(':'))
            {
                return false;
            }

            value = value[..zone];
        }

        return IPAddress.TryParse(value, out address);
    }

    /// <summary>The canonical text of the one address <paramref name="text"/> states, or false when it states none.</summary>
    public static bool TryCanonicalize(string? text, [NotNullWhen(true)] out string? canonical)
    {
        canonical = TryReadCanonical(text, out var address) ? address.ToString() : null;
        return canonical is not null;
    }

    /// <summary>
    /// The one address <paramref name="text"/> states, by the rules of <see cref="TryCanonicalize"/>: what its
    /// canonical text is written from, for a reader that needs the address itself (the API Gateway's EdgeTrust).
    /// </summary>
    public static bool TryReadCanonical(string? text, [NotNullWhen(true)] out IPAddress? address)
    {
        address = null;
        var value = text?.Trim();
        if (value is null || value.Length > MaxInputLength || value.Contains(','))
        {
            return false;
        }

        if (!TryParse(value, out address))
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return true;
    }

    /// <summary>Nothing, or a colon and a port of one to five digits.</summary>
    private static bool IsPortOrNothing(ReadOnlySpan<char> rest) =>
        rest.IsEmpty
        || (rest.Length is >= 2 and <= 6 && rest[0] == ':' && rest[1..].IndexOfAnyExceptInRange('0', '9') < 0);
}
