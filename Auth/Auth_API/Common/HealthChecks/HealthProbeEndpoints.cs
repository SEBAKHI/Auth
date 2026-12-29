using Auth.Shared.Http;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Auth_API.Common.HealthChecks;

/// <summary>
/// The two health probes, <c>/health</c> and <c>/ready</c>: the only endpoints this API maps
/// outside its controllers.
/// </summary>
/// <remarks>
/// Mapped here rather than in Program.cs so that a test builds exactly these endpoints, next to
/// the controllers', and reads the rate-limit policy each one carries from its metadata (OI-326).
/// An endpoint outside the controllers that opted into a policy counting the signed-in person
/// would otherwise count per person without ever being classified.
/// </remarks>
public static class HealthProbeEndpoints
{
    /// <summary>
    /// Maps both probes. Each carries the public-surface policy, with a ceiling of its own
    /// (<see cref="RateLimiting.PublicSurfaceCeiling"/>): they are exempt from the gateway token and
    /// answer anonymous callers directly. Each is marked as an endpoint a navigation from another
    /// site may reach (OI-326 B3, row 475 (d)).
    /// </summary>
    /// <param name="endpoints">Where the probes are mapped.</param>
    /// <param name="writeResponse">Writes a probe's report: the JSON breakdown per check.</param>
    public static void MapHealthProbes(this IEndpointRouteBuilder endpoints, Func<HttpContext, HealthReport, Task> writeResponse)
    {
        endpoints.MapHealthChecks("/health", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("live"),
            ResponseWriter = writeResponse
        }).RequireRateLimiting("public-surface").WithMetadata(new NavigableFromOtherSitesAttribute());
        endpoints.MapHealthChecks("/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready"),
            ResponseWriter = writeResponse
        }).RequireRateLimiting("public-surface").WithMetadata(new NavigableFromOtherSitesAttribute());
    }
}
