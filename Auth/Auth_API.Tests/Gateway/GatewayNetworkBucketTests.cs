using System.Net;
using System.Threading.RateLimiting;
using Auth.Shared.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// T-A6 (OI-326, OI-149), as a client meets the edge: a global bucket and a route's policy built
/// the way the gateway's Program.cs builds them while it holds none of the API's keys, on the
/// socket's address. With the keys (OI-326 PR C) a verified person counts on their own partitions,
/// and auth and api leave a request without a person to the global bucket, except authorize and its
/// resume, which keep this shape until PR E: GatewayCallerBucketsTests holds those. An IPv6 client counts on
/// its /64 and its /48, an IPv4 client on its address, and a refusal by either layer is the same
/// 429 with its wait. This project holds no reference to the gateway process; its Program.cs is
/// pinned by <see cref="Configuration.RateLimitSubjectGuardTests"/>.
/// </summary>
public sealed class GatewayNetworkBucketTests : IAsyncLifetime
{
    private const string Route = "/api/v1/auth/login";
    private const string Open = "/open";
    private const int Global = 4;
    private const int PerRoute = 2;

    private readonly RateLimitWideLayer _wide = new();
    private PartitionedRateLimiter<HttpContext> _global = null!;
    private IHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddRateLimiter(options =>
                    {
                        // As the gateway's Program.cs builds them, with small limits.
                        _global = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                            RateLimitSubject.Address(ClientId(context)).FixedWindow("v0:", _wide, "global", () => Window(Global)));
                        options.GlobalLimiter = _global;
                        options.AddPolicy("auth", context =>
                            RateLimitSubject.Address(ClientId(context)).FixedWindow("v0:", _wide, "auth", () => Window(PerRoute)));
                        options.OnRejected = (context, _) =>
                        {
                            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                            {
                                context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
                            }

                            return ValueTask.CompletedTask;
                        };
                    });
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseRateLimiter();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapPost(Route, () => Results.Ok()).RequireRateLimiting("auth");
                        // A route that names no policy: only the global bucket counts it.
                        endpoints.MapPost(Open, () => Results.Ok());
                    });
                }))
            .StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _host.StopAsync();
        _host.Dispose();
        _global.Dispose();
        _wide.Dispose();
    }

    private static RateLimitAddress ClientId(HttpContext context) =>
        RateLimitAddress.From(context.Connection.RemoteIpAddress);

    private static FixedWindowRateLimiterOptions Window(int permits) =>
        new() { PermitLimit = permits, Window = TimeSpan.FromHours(1), QueueLimit = 0 };

    private async Task<HttpContext> SendFromAsync(string address, string path = Route) =>
        await _host.GetTestServer().SendAsync(context =>
        {
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = path;
            context.Connection.RemoteIpAddress = IPAddress.Parse(address);
        });

    private async Task<int> StatusFromAsync(string address, string path = Route) => (await SendFromAsync(address, path)).Response.StatusCode;

    [Fact]
    public async Task TwoAddressesOfOneSlash64_ShareTheRoutesBucket()
    {
        (await StatusFromAsync("2001:db8:1:2::1")).Should().Be(StatusCodes.Status200OK);
        (await StatusFromAsync("2001:db8:1:2::2")).Should().Be(StatusCodes.Status200OK);
        (await StatusFromAsync("2001:db8:1:2:ffff::3")).Should().Be(StatusCodes.Status429TooManyRequests,
            "a new address of the same /64 is the same bucket");
        (await StatusFromAsync("2001:db8:1:3::1")).Should().Be(StatusCodes.Status200OK, "another /64 is another bucket");
    }

    [Fact]
    public async Task AnIPv4ClientInIPv6Form_IsTheIPv4Client()
    {
        (await StatusFromAsync("::ffff:203.0.113.7")).Should().Be(StatusCodes.Status200OK);
        (await StatusFromAsync("203.0.113.7")).Should().Be(StatusCodes.Status200OK);
        (await StatusFromAsync("::ffff:203.0.113.7")).Should().Be(StatusCodes.Status429TooManyRequests);
        (await StatusFromAsync("::ffff:203.0.113.8")).Should().Be(StatusCodes.Status200OK, "another IPv4 client is another bucket");
    }

    [Fact]
    public async Task TheSlash64sOfOneSlash48_ShareFiftyTimesTheRoutesNumber_AndTheRefusalSaysHowLongToWait()
    {
        for (var n = 0; n < RateLimitWideLayer.Factor; n++)
        {
            for (var i = 0; i < PerRoute; i++)
            {
                (await StatusFromAsync($"2001:db8:5:{n:x}::1")).Should().Be(StatusCodes.Status200OK);
            }
        }

        var refused = await SendFromAsync($"2001:db8:5:{RateLimitWideLayer.Factor:x}::1");
        refused.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests, "the /48 is spent");
        refused.Response.Headers.RetryAfter.ToString().Should().NotBeEmpty("the /48's refusal carries its wait, as any other");

        (await StatusFromAsync("2001:db8:6:1::1")).Should().Be(StatusCodes.Status200OK, "another /48 is another bucket");
    }

    /// <summary>
    /// The framework asks a limiter twice when it refuses: once to try, once to wait. A request the
    /// /48 refuses must spend nothing from its own /64 either time, or a network under a /48 that
    /// others filled would stay refused after the /48 recovered.
    /// </summary>
    [Fact]
    public async Task ARequestTheSlash48Refuses_SpendsNothingFromItsSlash64()
    {
        for (var n = 0; n < RateLimitWideLayer.Factor; n++)
        {
            for (var i = 0; i < Global; i++)
            {
                (await StatusFromAsync($"2001:db8:7:{n:x}::1", Open)).Should().Be(StatusCodes.Status200OK);
            }
        }

        const string neighbour = "2001:db8:7:ff::1";
        (await StatusFromAsync(neighbour, Open)).Should().Be(StatusCodes.Status429TooManyRequests, "the global /48 is spent");

        var statistics = _global.GetStatistics(new DefaultHttpContext { Connection = { RemoteIpAddress = IPAddress.Parse(neighbour) } })!;
        statistics.TotalSuccessfulLeases.Should().Be(0, "the neighbour's own window was never spent");
        statistics.CurrentAvailablePermits.Should().Be(0, "its /48 has no room, so neither has it");
    }
}
