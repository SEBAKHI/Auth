using System.Net;
using Auth_API.Common.HealthChecks;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// S14: each endpoint of the public surface has a ceiling of its own
/// (<see cref="PublicSurfaceCeiling"/>), so requests that wait on one refuse no other. On a running
/// host, with the real probes and the real partition, and a readiness check that waits as it does
/// behind a slow database.
/// </summary>
public sealed class PublicSurfaceCeilingTests : IAsyncLifetime
{
    private const int Ceiling = 16;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private readonly TaskCompletionSource _database = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _waiting = new(0);
    private IHost _host = null!;

    public async Task InitializeAsync() =>
        _host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddHealthChecks()
                        .AddCheck("process", () => HealthCheckResult.Healthy(), tags: ["live"])
                        .AddAsyncCheck("database", async () =>
                        {
                            _waiting.Release();
                            await _database.Task;
                            return HealthCheckResult.Healthy();
                        }, tags: ["ready"]);
                    services.AddRateLimiter(options =>
                    {
                        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                        options.AddPolicy("public-surface", httpContext =>
                            PublicSurfaceCeiling.Partition(httpContext, settingsVersion: 0));
                    });
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseRateLimiter();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapHealthProbes((_, _) => Task.CompletedTask);
                        endpoints.MapGet("/.well-known/jwks.json", () => "{}").RequireRateLimiting("public-surface");
                    });
                }))
            .StartAsync();

    public async Task DisposeAsync()
    {
        _database.TrySetResult();
        await _host.StopAsync();
        _host.Dispose();
        _waiting.Dispose();
    }

    [Fact]
    public async Task RequestsThatWaitForReadiness_RefuseReadinessAlone()
    {
        using var client = _host.GetTestClient();
        // The limit stands on the awaited task: HttpClient.Timeout does not end a request on the test
        // host while its check ignores the cancellation.
        async Task<HttpStatusCode> Ask(string path) => (await client.GetAsync(path).WaitAsync(Limit)).StatusCode;

        var waiting = Enumerable.Range(0, Ceiling).Select(_ => client.GetAsync("/ready")).ToList();
        for (var entered = 0; entered < Ceiling; entered++)
        {
            (await _waiting.WaitAsync(Limit)).Should().BeTrue("each of the sixteen is let in, and waits for the database");
        }

        (await Ask("/ready")).Should().Be(HttpStatusCode.TooManyRequests, "the ceiling is full");
        (await Ask("/READY")).Should().Be(HttpStatusCode.TooManyRequests, "it is the endpoint's, however the path is written");
        (await Ask("/health")).Should().Be(HttpStatusCode.OK, "liveness has a ceiling of its own");
        (await Ask("/.well-known/jwks.json")).Should().Be(HttpStatusCode.OK, "and so have the signing keys");

        _database.SetResult();
        (await Task.WhenAll(waiting).WaitAsync(Limit)).Should().OnlyContain(answer => answer.StatusCode == HttpStatusCode.OK);
    }

    /// <summary>No test runs Program.cs, so the one line that registers the ceiling is read from its source.</summary>
    [Fact]
    public void Program_RegistersThisCeiling_UnderThePolicysName()
    {
        var program = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "Program.cs"));

        program.Should().MatchRegex(
            @"options\.AddPolicy\(""public-surface"", httpContext =>\s*PublicSurfaceCeiling\.Partition\(httpContext, settingsVersion\(\)\)\);");
    }
}
