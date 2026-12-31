using API_Gateway.Forwarding;
using Auth.Shared.Diagnostics;
using Serilog.AspNetCore;

namespace API_Gateway;

/// <summary>
/// The gateway's request-log line (review of #234): the client each request was counted on, and, for a client a proxy
/// in front named and the gateway believed, that proxy's own address. Both shipped sinks write the message alone
/// (<c>{Message:lj}</c>), so what the line must show is in its template, not only in its properties.
/// </summary>
public static class GatewayRequestLog
{
    /// <summary>The framework's line, then the client, then the proxy when one was believed.</summary>
    public const string MessageTemplate =
        "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms for {ClientIP}{ThroughProxy}";

    /// <summary>The options <c>UseSerilogRequestLogging</c> runs with; the line's level is the one of both hosts.</summary>
    public static void Configure(RequestLoggingOptions options)
    {
        RequestLog.Configure(options);
        options.MessageTemplate = MessageTemplate;
        options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
        {
            diagnosticContext.Set("ClientIP", httpContext.Connection.RemoteIpAddress?.ToString());

            // The proxy a believed client came through: its address as a property of its own, and the clause the line
            // renders, empty for every other request, so the template never shows an unbound name.
            var edgePeer = httpContext.Features.Get<EdgePeer>();
            if (edgePeer is not null)
            {
                diagnosticContext.Set("EdgePeer", edgePeer.Address.ToString());
            }

            diagnosticContext.Set("ThroughProxy", edgePeer is null ? string.Empty : $" through the proxy {edgePeer.Address}");
            diagnosticContext.Set("UserAgent", httpContext.Request.Headers.UserAgent.ToString());

            if (httpContext.Request.Headers.TryGetValue("X-Correlation-ID", out var correlationId))
            {
                diagnosticContext.Set("CorrelationId", correlationId.ToString());
            }
        };
    }
}
