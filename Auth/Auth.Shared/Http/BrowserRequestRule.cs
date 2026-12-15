using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Auth.Shared.Http;

/// <summary>Where a request goes, as far as the barrier tells routes apart (OI-326 B3).</summary>
public enum BrowserRequestRoute
{
    /// <summary>Any other route.</summary>
    Other,

    /// <summary>Uploaded images and fonts, which every page that shows them may load.</summary>
    Static,

    /// <summary><c>GET auth/authorize</c>, which a linked app may frame to renew a sign-in silently.</summary>
    Authorize,
}

/// <summary>What the barrier does with a request.</summary>
public enum BrowserRequestOutcome
{
    /// <summary>The request goes on as before.</summary>
    Pass,

    /// <summary>The request goes on, and the gateway counts it in a partition of its own.</summary>
    PassCountedApart,

    /// <summary>The request is answered here, before anything counts it.</summary>
    Refuse,
}

/// <summary>
/// The barrier's decision: what to do, the rule that decided it (1 to 7; 0 for a request that is
/// not a browser's), and that rule's name for the log.
/// </summary>
public readonly record struct BrowserRequestVerdict(BrowserRequestOutcome Outcome, int Rule, string Reason);

/// <summary>
/// The one rule both hosts apply to a browser's request before anything counts it (OI-326 B3, the
/// owner's decision (d) on deviation row 474). The browser itself sets <c>Origin</c> and the Fetch
/// Metadata headers (<c>Sec-Fetch-Mode</c>, <c>Sec-Fetch-Site</c>, <c>Sec-Fetch-Dest</c>), and a
/// page cannot change them: so they say whether a request was made by a page of ours, by a navigation,
/// or by another site's page through an image, a <c>no-cors</c> fetch or a hidden frame, which no
/// legitimate use of these endpoints does.
/// </summary>
/// <remarks>
/// <para>
/// A browser request is one that carries <c>Sec-Fetch-Mode</c>, <c>Sec-Fetch-Site</c> or
/// <c>Origin</c>. Anything else (servers, tools, mail readers, browsers without Fetch Metadata)
/// passes as before. Only headers are read, and the <c>prompt</c> of <c>authorize</c>'s query;
/// never the body.
/// </para>
/// <list type="number">
/// <item>Static content passes to a GET or a HEAD, and is counted apart; any other method there is
/// judged by the rules below.</item>
/// <item><c>navigate</c> to a <c>document</c> passes: it loads a page in a window, so a page cannot
/// send it in the background. A navigation other than a GET or a HEAD is a form, which carries its
/// origin: it passes only from the same origin, an origin CORS allows or the request's own, as the
/// spec's table refuses "a form from an origin not listed" (F7 review of B3, finding 1). Still open, for the owner (deviation
/// row 475): a page may keep navigating a window it opened after one click, or itself before each
/// answer arrives, and so repeat a GET.</item>
/// <item><c>navigate</c> into an <c>iframe</c> or <c>frame</c> passes from the same origin or site.
/// From another site, only <c>GET auth/authorize</c> with <c>prompt=none</c> passes (a linked app's
/// silent renewal, which gets its <c>login_required</c> at once, as before), counted apart; any other
/// is refused.</item>
/// <item><c>navigate</c> to any other destination (<c>object</c>, <c>embed</c>…) is refused.</item>
/// <item><c>cors</c> or <c>same-origin</c> passes when the browser says same-origin, or when the
/// <c>Origin</c> is one CORS allows (the host's own CORS policy, so <c>*</c> counts in Development
/// only, as there); otherwise it is refused.</item>
/// <item><c>no-cors</c>, <c>websocket</c> and any other mode are refused.</item>
/// <item>No <c>Sec-Fetch-Mode</c> but an <c>Origin</c> (an older browser's POST) passes when the
/// origin is one CORS allows, or the request's own; <c>"null"</c> and any other are refused.</item>
/// </list>
/// <para>
/// Chromium 76 to 79 sent Fetch Metadata before <c>Sec-Fetch-Dest</c> existed: a navigation without
/// it, and a frame's navigation as <c>nested-navigate</c>. They are read as the destinations they were
/// (a document, a frame), so those browsers' navigations are judged as any other's.
/// </para>
/// <para>
/// What stays open: browsers that send no Fetch Metadata (Safari before 16.4) in their GET requests;
/// a device inside the network; an origin on the CORS list held by a registered party.
/// </para>
/// </remarks>
public static class BrowserRequestRule
{
    /// <summary>The Fetch Metadata header naming the request's mode.</summary>
    public const string ModeHeader = "Sec-Fetch-Mode";

    /// <summary>The Fetch Metadata header relating the requesting page's site to the target's.</summary>
    public const string SiteHeader = "Sec-Fetch-Site";

    /// <summary>The Fetch Metadata header naming what the response will be used as.</summary>
    public const string DestHeader = "Sec-Fetch-Dest";

    private static readonly Regex AuthorizePath = new(
        "^/api/v[0-9]+/auth/authorize/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Whether a browser made the request: it carries Fetch Metadata or an <c>Origin</c>.</summary>
    public static bool IsBrowserRequest(HttpRequest request) =>
        !StringValues.IsNullOrEmpty(request.Headers[ModeHeader])
        || !StringValues.IsNullOrEmpty(request.Headers[SiteHeader])
        || !StringValues.IsNullOrEmpty(request.Headers.Origin);

    /// <summary>
    /// The route class of <paramref name="request"/>: static when its host says so, the
    /// authorization endpoint for <c>GET auth/authorize</c> (the path both hosts see), else other.
    /// </summary>
    public static BrowserRequestRoute RouteOf(HttpRequest request, bool isStatic) =>
        isStatic ? BrowserRequestRoute.Static
        : HttpMethods.IsGet(request.Method) && AuthorizePath.IsMatch(request.Path.Value ?? string.Empty)
            ? BrowserRequestRoute.Authorize
            : BrowserRequestRoute.Other;

    /// <summary>Decides what happens to <paramref name="request"/>.</summary>
    /// <param name="request">The request; only its headers, and <c>authorize</c>'s <c>prompt</c>, are read.</param>
    /// <param name="route">Its route class (<see cref="RouteOf"/>).</param>
    /// <param name="isAllowedOrigin">Whether the host's CORS policy allows an origin.</param>
    public static BrowserRequestVerdict Judge(HttpRequest request, BrowserRequestRoute route, Func<string, bool> isAllowedOrigin)
    {
        if (!IsBrowserRequest(request))
        {
            return Pass(0, "not-a-browser-request");
        }

        if (IsStaticRead(request, route))
        {
            return Apart(1, "static");
        }

        var origin = request.Headers.Origin.ToString();
        var mode = Token(request.Headers[ModeHeader]);
        var destination = Token(request.Headers[DestHeader]);
        if (mode == "nested-navigate")
        {
            (mode, destination) = ("navigate", "iframe");
        }
        else if (mode == "navigate" && destination is null)
        {
            destination = "document";
        }

        switch (mode)
        {
            case "navigate":
                if (destination == "document")
                {
                    return HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)
                        || Token(request.Headers[SiteHeader]) == "same-origin"
                        || origin.Length > 0 && (isAllowedOrigin(origin) || IsOwnOrigin(request, origin))
                        ? Pass(2, "document")
                        : Refuse(2, "form-from-an-origin-not-allowed");
                }

                if (destination is "iframe" or "frame")
                {
                    if (Token(request.Headers[SiteHeader]) is "same-origin" or "same-site")
                    {
                        return Pass(3, "frame-of-the-same-site");
                    }

                    return route == BrowserRequestRoute.Authorize && AsksNoInteraction(request)
                        ? Apart(3, "framed-silent-sign-in")
                        : Refuse(3, "frame-from-another-site");
                }

                return Refuse(4, "navigation-to-another-destination");

            case "cors" or "same-origin":
                if (Token(request.Headers[SiteHeader]) == "same-origin")
                {
                    return Pass(5, "same-origin");
                }

                return origin.Length > 0 && isAllowedOrigin(origin)
                    ? Pass(5, "allowed-origin")
                    : Refuse(5, "origin-not-allowed");

            case null when origin.Length > 0:
                if (origin == "null")
                {
                    return Refuse(7, "opaque-origin");
                }

                return isAllowedOrigin(origin) || IsOwnOrigin(request, origin)
                    ? Pass(7, "allowed-origin-without-mode")
                    : Refuse(7, "origin-not-allowed-without-mode");

            default:
                // no-cors, websocket, any other mode, and a Sec-Fetch-Site with neither mode nor origin.
                return Refuse(6, "mode-not-allowed");
        }
    }

    /// <summary>A GET or a HEAD of static content: rule 1, which reads no origin.</summary>
    internal static bool IsStaticRead(HttpRequest request, BrowserRequestRoute route) =>
        route == BrowserRequestRoute.Static && (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method));

    /// <summary>A Fetch Metadata value as browsers send it (one lowercase token), or null when absent.</summary>
    private static string? Token(StringValues value) =>
        StringValues.IsNullOrEmpty(value) ? null : value.ToString().Trim().ToLowerInvariant();

    /// <summary>
    /// A silent renewal: one <c>prompt</c>, whose only value is <c>none</c>, read as the authorization
    /// handler reads it (a space-delimited list, matched case-insensitively).
    /// </summary>
    private static bool AsksNoInteraction(HttpRequest request) =>
        request.Query["prompt"] is { Count: 1 } prompt
        && (prompt[0] ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var only]
        && string.Equals(only, "none", StringComparison.OrdinalIgnoreCase);

    private static bool IsOwnOrigin(HttpRequest request, string origin) =>
        string.Equals(origin.TrimEnd('/'), $"{request.Scheme}://{request.Host.Value}", StringComparison.OrdinalIgnoreCase);

    private static BrowserRequestVerdict Pass(int rule, string reason) => new(BrowserRequestOutcome.Pass, rule, reason);

    private static BrowserRequestVerdict Apart(int rule, string reason) => new(BrowserRequestOutcome.PassCountedApart, rule, reason);

    private static BrowserRequestVerdict Refuse(int rule, string reason) => new(BrowserRequestOutcome.Refuse, rule, reason);
}
