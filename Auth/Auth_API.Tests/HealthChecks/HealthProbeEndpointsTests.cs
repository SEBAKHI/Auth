using System.Net;
using Auth_API.Common.HealthChecks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

namespace Auth_API.Tests.HealthChecks;

/// <summary>
/// The two probes, mapped by <see cref="HealthProbeEndpoints"/> since OI-326 moved them out of
/// Program.cs so the rate-limit classification can build them: <c>/health</c> runs the checks
/// tagged <c>live</c>, <c>/ready</c> those tagged <c>ready</c>, each report goes to the writer the
/// host passes, and both carry the public-surface ceiling, as when Program.cs mapped them inline.
/// </summary>
public sealed class HealthProbeEndpointsTests : IAsyncLifetime
{
    private readonly List<(string Path, string[] Checks)> _written = [];
    private IHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddHealthChecks()
                        .AddCheck("process", () => HealthCheckResult.Healthy(), tags: ["live"])
                        .AddCheck("database", () => HealthCheckResult.Healthy(), tags: ["ready"])
                        .AddCheck("signing-key", () => HealthCheckResult.Healthy(), tags: ["ready"]);
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints => endpoints.MapHealthProbes(Write));
                }))
            .StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _host.StopAsync();
        _host.Dispose();
    }

    private Task Write(HttpContext context, HealthReport report)
    {
        _written.Add((context.Request.Path.Value!, report.Entries.Keys.Order(StringComparer.Ordinal).ToArray()));
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData("/health", new[] { "process" })]
    [InlineData("/ready", new[] { "database", "signing-key" })]
    public async Task EachProbe_RunsTheChecksOfItsOwnTag_ThroughTheHostsWriter(string path, string[] checks)
    {
        using var client = _host.GetTestClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var written = _written.Should().ContainSingle().Subject;
        written.Path.Should().Be(path);
        written.Checks.Should().Equal(checks);
    }

    [Fact]
    public void BothProbes_CarryThePublicSurfaceCeiling()
    {
        var probes = _host.Services.GetRequiredService<EndpointDataSource>().Endpoints;

        probes.Select(endpoint => (endpoint as RouteEndpoint)?.RoutePattern.RawText).Should().BeEquivalentTo(["/health", "/ready"]);
        probes.Should().OnlyContain(endpoint => endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>() != null
            && endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName == "public-surface");
    }
}
