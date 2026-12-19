using Auth.Shared.Http;
using Yarp.ReverseProxy.Transforms;
using Yarp.ReverseProxy.Transforms.Builder;

namespace API_Gateway.Forwarding;

/// <summary>
/// The request transforms of every proxied route, in the order they run: the gateway token, the forwarded
/// headers set to what this process observed, every other header that names a client removed, the proof of the
/// client address over the value set (OI-332), and the correlation id.
/// </summary>
/// <remarks>
/// One method, called by Program.cs, so the tests run these same transforms through YARP's own builder: the
/// order the proof depends on is then checked in behaviour, against the YARP version this repository pins
/// (review of #232, R2-6).
/// </remarks>
public static class GatewayRequestTransforms
{
    /// <summary>
    /// The other headers a client or a proxy can name a client in (OI-332 PR 2, IP5), removed from every forwarded
    /// request whatever the caller sent. Under EdgeTrust the gateway has already read its own header from the
    /// incoming request, and the Auth API reads a client only from the proven X-Forwarded-For.
    /// </summary>
    public static readonly IReadOnlyList<string> RemovedClientHeaders =
    [
        ClientHeaderNames.RealIp,
        ClientHeaderNames.CfConnectingIp,
        ClientHeaderNames.TrueClientIp,
        ClientHeaderNames.Forwarded,
        ClientHeaderNames.ForwardedPrefix,
    ];

    /// <summary>Adds the transforms to a route's builder.</summary>
    /// <param name="builderContext">The route's transform builder.</param>
    /// <param name="gatewayToken">The token the Auth API expects; none is sent without one.</param>
    /// <param name="forwardedForProof">The forwarding key's proof; none is sent without one.</param>
    public static void Add(TransformBuilderContext builderContext, string? gatewayToken, ForwardedForProof? forwardedForProof)
    {
        // Add gateway token to all proxied requests (only if configured).
        //
        // The Remove is not defensive tidying and it deliberately sits OUTSIDE
        // the configured-token check. YARP copies inbound request headers by
        // default and nothing in this project's ReverseProxy configuration turns
        // that off, so a client that sends its own X-Gateway-Token has it
        // forwarded — and a bare Add would append to it, producing the two-value
        // header "theirs, ours". The API accepts the header only as one value equal
        // to its token, so that never matches and every such
        // request is rejected with 403. Stripping it unconditionally also means
        // a gateway running without a token cannot be used to smuggle one
        // through to the API. Same shape as the correlation-id transform below.
        builderContext.AddRequestTransform(context =>
        {
            context.ProxyRequest.Headers.Remove("X-Gateway-Token");
            if (!string.IsNullOrEmpty(gatewayToken))
            {
                context.ProxyRequest.Headers.Add("X-Gateway-Token", gatewayToken);
            }
            return ValueTask.CompletedTask;
        });

        // Forward client IP.
        //
        // Set, stated EXPLICITLY rather than left to the library default. The Auth
        // API counts every limit per network, and records every address, on the one
        // X-Forwarded-For value this process proves (the stamp below), so what that
        // value says is decided right here: Set replaces whatever the caller sent
        // with the address THIS process observed, while Append would preserve the
        // caller's value in front of it and put a caller's choice under the proof.
        // That is far too load-bearing to rest on a default parameter in a
        // dependency, which a package upgrade could change without a single line of
        // this repository moving.
        builderContext.AddXForwardedFor(action: ForwardedTransformActions.Set);
        builderContext.AddXForwardedHost(action: ForwardedTransformActions.Set);
        builderContext.AddXForwardedProto(action: ForwardedTransformActions.Set);

        // And no other header that names a client leaves this process: the explicit calls above turn off
        // the library defaults that would have removed Forwarded and reset X-Forwarded-Prefix, and nothing
        // else would remove the rest (OI-332 PR 2, IP5).
        builderContext.AddRequestTransform(context =>
        {
            foreach (var header in RemovedClientHeaders)
            {
                context.ProxyRequest.Headers.Remove(header);
            }

            // The proof a proxy in front adds stops here, under both modes: its secret never reaches the Auth API
            // (R2-23).
            context.ProxyRequest.Headers.Remove(EdgeProof.HeaderName);
            return ValueTask.CompletedTask;
        });

        // The proof of that address (OI-332): after the Set above, so it signs the value
        // as sent, and on every request. Any copy a client sent is removed first, always,
        // as the gateway token is; without a key none is sent. See ForwardedForProofStamp.
        builderContext.AddRequestTransform(context =>
        {
            ForwardedForProofStamp.Apply(context.ProxyRequest.Headers, forwardedForProof);
            return ValueTask.CompletedTask;
        });

        // Add correlation ID
        builderContext.AddRequestTransform(context =>
        {
            var correlationId = context.HttpContext.Request.Headers["X-Correlation-ID"].FirstOrDefault()
                ?? Guid.NewGuid().ToString();

            context.ProxyRequest.Headers.Remove("X-Correlation-ID");
            context.ProxyRequest.Headers.Add("X-Correlation-ID", correlationId);

            return ValueTask.CompletedTask;
        });
    }
}
