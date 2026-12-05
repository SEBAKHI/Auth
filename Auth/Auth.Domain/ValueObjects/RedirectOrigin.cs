using System.Diagnostics.CodeAnalysis;

namespace Auth.Domain.ValueObjects;

/// <summary>
/// The origin of a redirect URI (RFC 6454): the scheme and host in lower case, and the port when it
/// is not the scheme's default. It names the program a person signs in to an application through:
/// a delegation consent is kept per (person, application, origin) (OI-293 P5), so a second program
/// registered on the same application is asked again.
/// </summary>
/// <remarks>
/// Always made from a redirect URI this server validated or stored, never from a value a page
/// sends. Registration admits only absolute <c>https</c> addresses, and <c>http</c> on the loopback
/// hosts, so every registered address has one. An address that yields none (not absolute, another
/// scheme, a stored address older than the rule) or an origin longer than <see cref="MaxLength"/>
/// gives no origin, and the caller refuses: an origin is never cut short to fit.
/// </remarks>
public sealed record class RedirectOrigin
{
    /// <summary>The longest origin kept: the <c>DelegationConsents.RedirectOrigin</c> column.</summary>
    public const int MaxLength = 300;

    private RedirectOrigin(string value)
    {
        Value = value;
    }

    /// <summary>The origin, for example <c>https://app.example.com</c> or <c>http://localhost:5173</c>.</summary>
    public string Value { get; }

    /// <summary>
    /// The origin of <paramref name="redirectUri"/>: <c>https://App.Example.com:443/cb</c> gives
    /// <c>https://app.example.com</c>, <c>http://localhost:5173/cb</c> gives
    /// <c>http://localhost:5173</c>. Path, query, fragment and user information are dropped.
    /// </summary>
    /// <returns>False when the address is not an absolute http or https address, or its origin is too long.</returns>
    public static bool TryFrom(string? redirectUri, [NotNullWhen(true)] out RedirectOrigin? origin)
    {
        origin = null;

        if (string.IsNullOrWhiteSpace(redirectUri) ||
            !Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            string.IsNullOrEmpty(uri.Host))
        {
            return false;
        }

        // Uri keeps an IPv6 host in its brackets, as an origin writes it.
        var value = uri.IsDefaultPort
            ? $"{uri.Scheme}://{uri.Host.ToLowerInvariant()}"
            : $"{uri.Scheme}://{uri.Host.ToLowerInvariant()}:{uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

        if (value.Length > MaxLength)
        {
            return false;
        }

        origin = new RedirectOrigin(value);
        return true;
    }

    /// <inheritdoc />
    public override string ToString() => Value;
}
