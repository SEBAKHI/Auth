using System.Net;
using Microsoft.AspNetCore.Http;

namespace API_Gateway.Forwarding;

/// <summary>The address of the proxy a believed client came through, for the request log (review of #234).</summary>
/// <param name="Address">The proxy's own address: the connection's, before the client replaced it.</param>
public sealed record EdgePeer(IPAddress Address);

/// <summary>
/// Under <see cref="EdgeTrustMode.TrustedProxies"/>, puts the client a known proxy names in the request's
/// connection address, before anything reads it (OI-332 PR 2, IP6), and counts every request from the proxy's
/// networks whose client it did not believe (<see cref="EdgeProxyClientUnread"/>, R2-23), and every request with the
/// valid proof from outside them (review of #234).
/// </summary>
/// <remarks>
/// Everything in the gateway reads the client from the connection: every rate limit, the browser request barrier,
/// the request log, and the forwarded-for header the gateway sets and proves to the Auth API. Set here, first in
/// the pipeline, the proof is computed on the client the gateway resolved. A request from any other connection, or
/// one whose client is not believed (<see cref="EdgeClientResolver"/>), keeps its own address. Registered only
/// under that mode.
/// </remarks>
public sealed class EdgeClientMiddleware(RequestDelegate next, EdgeClientResolver resolver, EdgeProxyClientUnread unread)
{
    public Task InvokeAsync(HttpContext context)
    {
        var reading = resolver.Read(context);
        if (reading.ProvenFromOutside is { } network)
        {
            unread.CountProvenFromOutside(network);
        }
        else if (reading.Proxy is { } proxy)
        {
            unread.Count(reading.Unread);
            if (reading.Client is { } client)
            {
                context.Features.Set(new EdgePeer(proxy));
                context.Connection.RemoteIpAddress = client;
            }
        }

        return next(context);
    }
}
