using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Model;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// The gateway's routes as YARP builds them from the gateway's own <c>appsettings.json</c>: it says
/// which route a request takes, and forwards nothing. Not the file a deployment adds to it.
/// </summary>
internal sealed class BuiltGatewayRoutes : IAsyncDisposable
{
    private const string Taken = "route.taken";
    private readonly IHost _host;

    private BuiltGatewayRoutes(IHost host) => _host = host;

    public static async Task<BuiltGatewayRoutes> StartAsync()
    {
        var proxy = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(ApiSourceScan.SolutionDirectory(), "API_Gateway", "appsettings.json"))
            // The file's address is a placeholder, and nothing here may ask it.
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ReverseProxy:Clusters:auth-cluster:Destinations:auth-api:Address"] = "http://localhost",
                ["ReverseProxy:Clusters:auth-cluster:HealthCheck:Active:Enabled"] = "false",
            })
            .Build()
            .GetSection("ReverseProxy");

        // YARP refuses a route whose policy is not registered; what each counts is not read here.
        var policies = proxy.GetSection("Routes").GetChildren()
            .Select(route => route["RateLimiterPolicy"])
            .OfType<string>()
            .Distinct();

        var host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddRateLimiter(options =>
                    {
                        foreach (var policy in policies)
                        {
                            options.AddPolicy(policy, _ => RateLimitPartition.GetNoLimiter(policy));
                        }
                    });
                    services.AddReverseProxy().LoadFromConfig(proxy);
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.Use((HttpContext context, RequestDelegate _) =>
                    {
                        context.Items[Taken] = context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>()?.Config;
                        return Task.CompletedTask;
                    });
                    app.UseEndpoints(endpoints => endpoints.MapReverseProxy());
                }))
            .StartAsync();

        return new BuiltGatewayRoutes(host);
    }

    /// <summary>The route a request takes, or null when the gateway passes it to no one.</summary>
    public async Task<RouteConfig?> RouteOfAsync(string method, string path)
    {
        var context = await _host.GetTestServer().SendAsync(request =>
        {
            request.Request.Method = method;
            request.Request.Path = path;
        });

        return context.Items[Taken] as RouteConfig;
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync();
        _host.Dispose();
    }
}
