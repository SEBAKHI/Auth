using Microsoft.AspNetCore.Http;

namespace API_Gateway.Forwarding;

/// <summary>
/// Under <see cref="EdgeTrustMode.TrustedProxies"/>, puts the client a known proxy names in the request's
/// connection address, before anything reads it (OI-332 PR 2, IP6).
/// </summary>
/// <remarks>
/// Everything in the gateway reads the client from the connection: every rate limit, the browser request barrier,
/// the request log, and the forwarded-for header the gateway sets and proves to the Auth API. Set here, first in
/// the pipeline, the proof is computed on the client the gateway resolved. A request from any other connection
/// keeps its own address (<see cref="EdgeTrustSettings.ClientBehind"/>). Registered only under that mode.
/// </remarks>
public sealed class EdgeClientMiddleware(RequestDelegate next, EdgeTrustSettings edgeTrust)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (edgeTrust.ClientBehind(context) is { } client)
        {
            context.Connection.RemoteIpAddress = client;
        }

        return next(context);
    }
}
