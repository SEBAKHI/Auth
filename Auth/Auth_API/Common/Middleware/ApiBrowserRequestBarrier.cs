using Auth.Domain.Errors;
using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using Auth_API.Common.Errors;

namespace Auth_API.Common.Middleware;

/// <summary>
/// The API's wiring of the browser request barrier (OI-326 B3): Program.cs and the endpoint tests
/// put the same barrier into their pipelines through it.
/// </summary>
public static class ApiBrowserRequestBarrier
{
    /// <param name="app">The API's pipeline, right after CORS.</param>
    /// <param name="uploadsPath">
    /// Where the uploaded images and fonts are served. They are served before CORS; one that is not
    /// found falls through to here, and stays static.
    /// </param>
    public static IApplicationBuilder UseApiBrowserRequestBarrier(this IApplicationBuilder app, PathString uploadsPath) =>
        app.UseBrowserRequestBarrier(new BrowserRequestBarrierOptions
        {
            IsStatic = context => context.Request.Path.StartsWithSegments(uploadsPath),
            // The endpoint routing matched before the barrier (WebApplication routes first): a GET of
            // one marked as people are sent to from other sites, as the gateway's list names them.
            IsNavigableFromOtherSites = context =>
                HttpMethods.IsGet(context.Request.Method)
                && context.GetEndpoint()?.Metadata.GetMetadata<NavigableFromOtherSitesAttribute>() is not null,
            // The network, as the limiter's refusal line names it.
            ClientNetwork = context => RateLimitAddress.Parse(context.ResolveClientAddress().Address).Network,
            Refuse = context => ProblemMapping.Reject(context, BrowserRequestErrors.ContextNotAllowed),
        });
}
