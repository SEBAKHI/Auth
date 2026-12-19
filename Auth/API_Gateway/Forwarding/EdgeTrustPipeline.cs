using Microsoft.AspNetCore.Builder;

namespace API_Gateway.Forwarding;

/// <summary>
/// The edge step of the gateway's pipeline, by the mode it starts in (OI-332 PR 2): one place Program.cs and the tests
/// run, so a test of a mode runs the pipeline as that mode registers it (review of #234).
/// </summary>
public static class EdgeTrustPipeline
{
    /// <summary>
    /// Under <see cref="EdgeTrustMode.TrustedProxies"/> the client a known proxy names replaces the connection's
    /// address (<see cref="EdgeClientMiddleware"/>); otherwise every request is counted for
    /// <c>edge.forwarded-headers-seen</c> (<see cref="ForwardedHeadersSeenMiddleware"/>). First in the pipeline, before
    /// anything reads the connection's address.
    /// </summary>
    public static IApplicationBuilder UseEdgeTrust(this IApplicationBuilder app, EdgeTrustSettings edgeTrust) =>
        edgeTrust.Mode == EdgeTrustMode.TrustedProxies
            ? app.UseMiddleware<EdgeClientMiddleware>()
            : app.UseMiddleware<ForwardedHeadersSeenMiddleware>();
}
