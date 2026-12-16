using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;

namespace Auth.Shared.Http;

/// <summary>
/// Marks an endpoint people are sent to from other sites (OI-326 B3, row 475 (d)): a linked
/// application's sign-in and sign-out, the public privacy pages, the discovery documents and the
/// health probes. A top-level navigation from another site reaches only such an endpoint, and is
/// counted apart. The API reads this from the matched endpoint; the gateway, which reads none of the
/// API's endpoints, reads <see cref="CrossSiteNavigationTargets"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = false)]
public sealed class NavigableFromOtherSitesAttribute : Attribute;

/// <summary>
/// The endpoints marked <see cref="NavigableFromOtherSitesAttribute"/>, as path templates, for the
/// gateway. A guard keeps this list and the API's marked endpoints equal, in both directions.
/// </summary>
public static class CrossSiteNavigationTargets
{
    /// <summary>The templates: a segment in braces is one segment of any value; letters match in any case.</summary>
    public static IReadOnlyList<string> Templates { get; } =
    [
        "/api/v{version}/auth/authorize",
        "/api/v{version}/auth/authorize/resume",
        "/api/v{version}/auth/end-session",
        "/privacy",
        "/privacy/{language}",
        "/privacy/v{version}/{language}",
        "/.well-known/openid-configuration",
        "/.well-known/jwks.json",
        "/.well-known/public-key.pem",
        "/health",
        "/ready",
    ];

    private static readonly Regex[] Patterns = Templates.Select(Pattern).ToArray();

    /// <summary>Whether <paramref name="request"/> is a GET of one of the <see cref="Templates"/>.</summary>
    public static bool Contains(HttpRequest request) =>
        HttpMethods.IsGet(request.Method) && Patterns.Any(pattern => pattern.IsMatch(request.Path.Value ?? string.Empty));

    private static Regex Pattern(string template) => new(
        "^" + Regex.Replace(Regex.Escape(template), @"\\\{[^}]+}", "[^/]+") + "/?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
