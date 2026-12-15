using Auth.Shared.Http.ErrorContract;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Auth.Shared.Http;

/// <summary>What a host tells the barrier (OI-326 B3): the parts that differ between the two hosts.</summary>
public sealed class BrowserRequestBarrierOptions
{
    /// <summary>Whether the request is for uploaded static content (images and fonts).</summary>
    public required Func<HttpContext, bool> IsStatic { get; init; }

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
    private readonly ILogger<BrowserRequestBarrierMiddleware> _logger;

    public BrowserRequestBarrierMiddleware(
        RequestDelegate next,
        BrowserRequestBarrierOptions options,
        ICorsPolicyProvider cors,
        ILogger<BrowserRequestBarrierMiddleware> logger)
    {
        _next = next;
        _options = options;
        _cors = cors;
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
        // only when the rule may read it: the request names an origin and is not for static content.
        var route = BrowserRequestRule.RouteOf(request, _options.IsStatic(context));
        var policy = route == BrowserRequestRoute.Static || StringValues.IsNullOrEmpty(request.Headers.Origin)
            ? null
            : await _cors.GetPolicyAsync(context, policyName: null);
        var verdict = BrowserRequestRule.Judge(
            request,
            route,
            origin => policy is not null && (policy.AllowAnyOrigin || policy.IsOriginAllowed(origin)));

        switch (verdict.Outcome)
        {
            case BrowserRequestOutcome.Refuse:
                BrowserRequestBarrier.WriteRefusal(_logger, context, verdict, _options.ClientNetwork(context));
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

    internal static readonly object CountedApartItem = new();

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
    /// The partition a request the barrier let through apart belongs to (<c>static</c>, or
    /// <c>framed-silent-sign-in</c>); null for any other request.
    /// </summary>
    public static string? CountedApart(HttpContext context) =>
        context.Items.TryGetValue(CountedApartItem, out var apart) ? apart as string : null;

    /// <summary>
    /// <paramref name="prefix"/>, followed by the request's own partition when the barrier counts it
    /// apart: a page every site may make a browser load (images, fonts, a silent sign-in in a frame)
    /// fills that partition, at the same numbers, never the network's own.
    /// </summary>
    public static string PartitionPrefix(string prefix, HttpContext context) =>
        CountedApart(context) is { } apart ? $"{prefix}{apart}:" : prefix;

    /// <summary>
    /// The refusal's line, at the level of the limiter's: the rule, the three Fetch Metadata values,
    /// the origin's scheme and host, and the client's network. Never the query string, and never a
    /// route value: the route is named by its template (<see cref="LoggedRoute"/>).
    /// </summary>
    internal static void WriteRefusal(ILogger logger, HttpContext context, BrowserRequestVerdict verdict, string? network)
    {
        var headers = context.Request.Headers;
        logger.LogWarning(
            "Browser request refused {Method} {Route}: rule {Rule} ({Reason}), mode {Mode}, site {Site}, dest {Dest}, origin {Origin}, client {ClientId}",
            context.Request.Method,
            LoggedRoute(context),
            verdict.Rule,
            verdict.Reason,
            Logged(headers[BrowserRequestRule.ModeHeader]),
            Logged(headers[BrowserRequestRule.SiteHeader]),
            Logged(headers[BrowserRequestRule.DestHeader]),
            LoggedOrigin(headers.Origin),
            network ?? "unknown");
    }

    /// <summary>
    /// The matched endpoint's route template, so a secret a path carries (an invitation's token) never
    /// reaches the line; with no endpoint, the path, cut short and without control characters.
    /// </summary>
    private static string LoggedRoute(HttpContext context)
    {
        if (context.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: { Length: > 0 } template })
        {
            return template;
        }

        const int Longest = 128;
        var path = context.Request.Path.Value ?? "/";
        var shown = new string(path.Take(Longest).Select(c => char.IsControl(c) ? '?' : c).ToArray());
        return path.Length > Longest ? shown + "…" : shown;
    }

    /// <summary>A Fetch Metadata value as a browser sends it, else <c>other</c>: a client's text never reaches the log.</summary>
    private static string Logged(StringValues value)
    {
        if (StringValues.IsNullOrEmpty(value))
        {
            return "none";
        }

        var token = value.ToString().Trim().ToLowerInvariant();
        return token.Length is > 0 and <= 32 && token.All(c => c is >= 'a' and <= 'z' or '-') ? token : "other";
    }

    /// <summary>The origin's scheme and host only, or <c>none</c>, <c>null</c> or <c>invalid</c>.</summary>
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

        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? $"{uri.Scheme}://{uri.IdnHost}"
            : "invalid";
    }
}
