using System.Text;
using Auth.Shared.Diagnostics;
using Auth.Shared.Http.ErrorContract;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Auth.Shared.Http;

/// <summary>What a host tells the barrier (OI-326 B3): the parts that differ between the two hosts.</summary>
public sealed class BrowserRequestBarrierOptions
{
    /// <summary>Whether the request is for uploaded static content (images and fonts).</summary>
    public required Func<HttpContext, bool> IsStatic { get; init; }

    /// <summary>
    /// Whether the request's endpoint is one people are sent to from other sites (row 475 (d)): the
    /// API reads <see cref="NavigableFromOtherSitesAttribute"/> on the matched endpoint, the gateway
    /// <see cref="CrossSiteNavigationTargets"/>. Asked only for a navigation from another site.
    /// </summary>
    public required Func<HttpContext, bool> IsNavigableFromOtherSites { get; init; }

    /// <summary>The client's network, as the host's limiter names it in its refusal lines.</summary>
    public required Func<HttpContext, string?> ClientNetwork { get; init; }

    /// <summary>
    /// Refuses the request as the host refuses with a catalog code: sets the status and records
    /// <see cref="BrowserRequestBarrier.RefusalCode"/>, and writes no body (ADR 0001).
    /// </summary>
    public required Action<HttpContext> Refuse { get; init; }
}

/// <summary>
/// Runs <see cref="BrowserRequestRule"/> in a host's pipeline, between CORS and its first count
/// (OI-326 B3): after CORS, so a refusal carries CORS's headers and no preflight reaches it; before
/// the first count, so a refused request spends nothing.
/// </summary>
public sealed class BrowserRequestBarrierMiddleware
{
    private readonly RequestDelegate _next;
    private readonly BrowserRequestBarrierOptions _options;
    private readonly ICorsPolicyProvider _cors;
    private readonly RefusalTally _tally;
    private readonly ILogger<BrowserRequestBarrierMiddleware> _logger;

    public BrowserRequestBarrierMiddleware(
        RequestDelegate next,
        BrowserRequestBarrierOptions options,
        ICorsPolicyProvider cors,
        RefusalTally tally,
        ILogger<BrowserRequestBarrierMiddleware> logger)
    {
        _next = next;
        _options = options;
        _cors = cors;
        _tally = tally;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (!BrowserRequestRule.IsBrowserRequest(request))
        {
            await _next(context);
            return;
        }

        // The host's own CORS policy, so an origin is allowed exactly when CORS allows it; asked
        // only when the rule may read it: the request names an origin and is not a read of static
        // content.
        var route = BrowserRequestRule.RouteOf(request, _options.IsStatic(context));
        var policy = BrowserRequestRule.IsStaticRead(request, route) || StringValues.IsNullOrEmpty(request.Headers.Origin)
            ? null
            : await _cors.GetPolicyAsync(context, policyName: null);
        var verdict = BrowserRequestRule.Judge(
            request,
            route,
            () => _options.IsNavigableFromOtherSites(context),
            origin => policy is not null && (policy.AllowAnyOrigin || policy.IsOriginAllowed(origin)));

        switch (verdict.Outcome)
        {
            case BrowserRequestOutcome.Refuse:
                var network = _options.ClientNetwork(context) ?? "unknown";
                if (_tally.IsFirst($"Browser request refused by rule {verdict.Rule} ({verdict.Reason})", $"client {network}"))
                {
                    BrowserRequestBarrier.WriteRefusal(_logger, context, verdict, network);
                }

                _options.Refuse(context);
                return;

            case BrowserRequestOutcome.PassCountedApart:
                context.Items[BrowserRequestBarrier.CountedApartItem] = verdict.Reason;
                break;
        }

        await _next(context);
    }
}

/// <summary>The barrier's wiring, its refusal and the partition it counts apart (OI-326 B3).</summary>
public static class BrowserRequestBarrier
{
    /// <summary>
    /// The published catalog code of a refusal (403), as the gateway records it: it cannot reach
    /// the API's error catalog, where the same code is built (<c>BrowserRequestErrors</c>).
    /// </summary>
    public const string RefusalCode = "BrowserRequest.ContextNotAllowed";

    /// <summary>
    /// The partition of the account bar read with no verified identity, at the gateway while it holds the
    /// API's keys (OI-326 PR D, the owner's decision of 2026-12-16, row 483): every page of a linked
    /// application reads the bar, so a visitor's reads count apart at the same numbers, and a full partition
    /// hides the bar from visitors and never refuses anyone's sign-in.
    /// </summary>
    public const string VisitorAccountBar = "visitor-account-bar";

    internal static readonly object CountedApartItem = new();

    /// <summary>
    /// Counts a visitor's account bar apart, in <see cref="VisitorAccountBar"/>: a request the barrier itself
    /// counts apart keeps its partition.
    /// </summary>
    public static void CountVisitorAccountBarApart(HttpContext context) =>
        context.Items.TryAdd(CountedApartItem, VisitorAccountBar);

    /// <summary>Puts the barrier into the pipeline, where the host's comment says why.</summary>
    public static IApplicationBuilder UseBrowserRequestBarrier(this IApplicationBuilder app, BrowserRequestBarrierOptions options) =>
        app.UseMiddleware<BrowserRequestBarrierMiddleware>(options);

    /// <summary>
    /// The gateway's refusal: 403 and <see cref="RefusalCode"/>, no body; the status-code pages
    /// write the problem.
    /// </summary>
    public static void RecordRefusal(HttpContext context)
    {
        context.Items[ProblemItems.Code] = RefusalCode;
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
    }

    /// <summary>
    /// The partition a request the barrier let through apart belongs to (<c>static</c>,
    /// <c>cross-site-navigation</c>, <c>framed-silent-sign-in</c> or <c>framed-sign-out</c>), or the
    /// gateway's <see cref="VisitorAccountBar"/>; null for any other request.
    /// </summary>
    public static string? CountedApart(HttpContext context) =>
        context.Items.TryGetValue(CountedApartItem, out var apart) ? apart as string : null;

    /// <summary>
    /// <paramref name="prefix"/>, followed by the request's own partition when the barrier counts it
    /// apart: a page every site may make a browser load (images, fonts, a navigation from another
    /// site, a silent sign-in or a sign-out in a frame) fills that partition, at the same numbers,
    /// never the network's own.
    /// </summary>
    public static string PartitionPrefix(string prefix, HttpContext context) =>
        PartitionPrefix(prefix, CountedApart(context));

    /// <summary>
    /// <paramref name="prefix"/>, followed by <paramref name="apart"/> when there is one: the same key
    /// as <see cref="PartitionPrefix(string, HttpContext)"/>, for a class that took the partition from
    /// the request before the limiter ran.
    /// </summary>
    public static string PartitionPrefix(string prefix, string? apart) =>
        apart is null ? prefix : $"{prefix}{apart}:";

    /// <summary>
    /// The refusal's line, at the level of the limiter's: the rule, the three Fetch Metadata values,
    /// the origin's scheme and host, and the client's network. Never the query string, and never a
    /// route value: the route is named by its template (<see cref="LoggedRequest.Route"/>), and the
    /// method and the Fetch Metadata values only as tokens (<see cref="LoggedRequest.Token"/>).
    /// </summary>
    internal static void WriteRefusal(ILogger logger, HttpContext context, BrowserRequestVerdict verdict, string network)
    {
        var headers = context.Request.Headers;
        logger.LogWarning(
            "Browser request refused {Method} {Route}: rule {Rule} ({Reason}), mode {Mode}, site {Site}, dest {Dest}, origin {Origin}, client {ClientId}",
            LoggedRequest.Token(context.Request.Method),
            LoggedRequest.Route(context),
            verdict.Rule,
            verdict.Reason,
            Logged(headers[BrowserRequestRule.ModeHeader]),
            Logged(headers[BrowserRequestRule.SiteHeader]),
            Logged(headers[BrowserRequestRule.DestHeader]),
            LoggedOrigin(headers.Origin),
            network);
    }

    /// <summary>A Fetch Metadata value as a browser sends it (lowercase), through the line's one token filter.</summary>
    private static string Logged(StringValues value) =>
        LoggedRequest.Token(StringValues.IsNullOrEmpty(value) ? null : value.ToString().ToLowerInvariant());

    /// <summary>
    /// The origin's scheme and host only, or <c>none</c>, <c>null</c> or <c>invalid</c>. An origin that
    /// is not all ASCII is <c>invalid</c>: browsers send a host in its ASCII form, and its Unicode
    /// form is never converted here.
    /// </summary>
    private static string LoggedOrigin(StringValues origin)
    {
        if (StringValues.IsNullOrEmpty(origin))
        {
            return "none";
        }

        var value = origin.ToString();
        if (value == "null")
        {
            return "null";
        }

        return Ascii.IsValid(value) && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? $"{uri.Scheme}://{uri.Host}"
            : "invalid";
    }
}
