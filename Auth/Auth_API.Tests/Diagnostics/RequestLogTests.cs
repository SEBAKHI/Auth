using System.Threading.RateLimiting;
using API_Gateway;
using Auth.Shared.Diagnostics;
using Auth.Shared.Http;
using Auth.Shared.Http.ErrorContract;
using Auth.Shared.RateLimiting;
using Auth_API.Common.Logging;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using Auth_Localization.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.AspNetCore;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Hosting;

namespace Auth_API.Tests.Diagnostics;

/// <summary>
/// The level of each host's request line (<see cref="RequestLog"/>): what the rate limiter let through at Information,
/// a fault or a status above 499 at Error, and at Debug, below the level the hosts ship with, everything answered before
/// a limiter let it through and every 429, wherever it was decided. On a pipeline in the hosts' order, with each host's
/// own options.
/// </summary>
/// <remarks>
/// Deliberate breaks, each seen red here: the mark before <c>UseRateLimiter</c> (the pin, and the 429 of the pipeline);
/// a 429 at the level of what was let through.
/// </remarks>
public sealed class RequestLogTests
{
    private const string AppOrigin = "https://app.example.com";

    public static TheoryData<string, string, string, int, LogEventLevel> Answers()
    {
        var data = new TheoryData<string, string, string, int, LogEventLevel>();
        foreach (var host in new[] { "Auth_API", "API_Gateway" })
        {
            data.Add(host, "GET", "/ok", 200, LogEventLevel.Information);
            data.Add(host, "GET", "/nowhere", 404, LogEventLevel.Information);
            data.Add(host, "GET", "/once", 429, LogEventLevel.Debug);
            data.Add(host, "GET", "/late", 429, LogEventLevel.Debug);
            data.Add(host, "GET", "/passed-on", 429, LogEventLevel.Debug);
            data.Add(host, "GET", "/ok?from=elsewhere", 403, LogEventLevel.Debug);
            data.Add(host, "OPTIONS", "/ok", 204, LogEventLevel.Debug);
            data.Add(host, "GET", "/ok?over=http", 307, LogEventLevel.Debug);
            data.Add(host, "GET", "/fault", 500, LogEventLevel.Error);
            data.Add(host, "GET", "/unavailable", 503, LogEventLevel.Error);
            data.Add(host, "GET", "/ok?early=fault", 500, LogEventLevel.Error);
            data.Add(host, "GET", "/ok?early=unavailable", 503, LogEventLevel.Error);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Answers))]
    public async Task TheRequestLine_HasTheLevelOfItsAnswer(string host, string method, string path, int status, LogEventLevel level)
    {
        var sink = new CollectingSink();
        using var app = await StartAsync(host, sink);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri(path.EndsWith("over=http", StringComparison.Ordinal) ? "http://localhost" : "https://localhost");
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "OPTIONS")
        {
            request.Headers.Add("Origin", AppOrigin);
            request.Headers.Add("Access-Control-Request-Method", "GET");
        }

        if (path.EndsWith("from=elsewhere", StringComparison.Ordinal))
        {
            // A page on another site asks with fetch(…, {mode: "no-cors"}): the barrier refuses it.
            request.Headers.Add("Sec-Fetch-Mode", "no-cors");
            request.Headers.Add("Sec-Fetch-Site", "cross-site");
            request.Headers.Add("Sec-Fetch-Dest", "empty");
        }

        if (path == "/once")
        {
            (await client.GetAsync(path)).StatusCode.Should().Be(System.Net.HttpStatusCode.OK, "the limit's one permit");
            sink.Events.Clear();
        }

        ((int)(await client.SendAsync(request)).StatusCode).Should().Be(status);

        var line = sink.Events.Should().ContainSingle("one line for each request").Which;
        line.Level.Should().Be(level);
        line.RenderMessage().Should().Contain($"responded {status}");
    }

    /// <summary>
    /// The mark says "the limiter let this through" only where it stands: straight after the limiter, with nothing between.
    /// </summary>
    [Theory]
    [InlineData("Auth_API", "app.UseSerilogRequestLogging(RequestLog.Configure);")]
    [InlineData("API_Gateway", "app.UseSerilogRequestLogging(GatewayRequestLog.Configure);")]
    public void BothHosts_MarkWhatTheLimiterLetThrough_RightAfterIt(string host, string requestLogging)
    {
        var program = ProgramText.WithoutComments(host);

        program.Should().MatchRegex(@"app\.UseRateLimiter\(\);\s+app\.UseAdmittedRequests\(\);");
        System.Text.RegularExpressions.Regex.Matches(program, @"UseAdmittedRequests\(").Should().ContainSingle();
        program.IndexOf(requestLogging, StringComparison.Ordinal).Should().BePositive()
            .And.BeLessThan(program.IndexOf("app.UseRateLimiter();", StringComparison.Ordinal));
    }

    /// <summary>
    /// The one setting that brings a refused request's own line back (the deployment guide, section I), over the levels
    /// each host ships with and over a default raised to Warning, read as each host reads it.
    /// </summary>
    [Theory]
    [InlineData("Auth_API")]
    [InlineData("API_Gateway")]
    public void TheGuidesSetting_WritesTheLinesBelowInformationToo(string host)
    {
        IsWritten(host).Should().BeFalse("as shipped, a refused request's own line is below the level");
        IsWritten(host, ("Serilog:MinimumLevel:Default", "Warning"), ("Serilog:MinimumLevel:Override:Serilog.AspNetCore", "Debug"))
            .Should().BeTrue();
    }

    /// <summary>Whether the host's levels write a request line at Debug, under its shipped levels and <paramref name="settings"/>.</summary>
    private static bool IsWritten(string host, params (string Key, string Value)[] settings)
    {
        var shipped = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(ApiSourceScan.SolutionDirectory(), host, "appsettings.json"))
            .Build();
        // The levels alone: the sinks would write files.
        var levels = new ConfigurationBuilder()
            .AddInMemoryCollection(shipped.GetSection("Serilog:MinimumLevel").AsEnumerable().Where(entry => entry.Value is not null))
            .AddInMemoryCollection(settings.Select(entry => KeyValuePair.Create<string, string?>(entry.Key, entry.Value)))
            .Build();
        var configuration = new LoggerConfiguration().ReadFrom.Configuration(levels);
        if (host == "Auth_API")
        {
            var switches = new LoggingLevelSwitchRegistry();
            switches.ApplyFrom(levels);
            configuration.MinimumLevel.ControlledBy(switches.Default);
            foreach (var (name, level) in switches.Overrides)
            {
                configuration.MinimumLevel.Override(name, level);
            }
        }

        using var logger = configuration.CreateLogger();
        return logger.ForContext<RequestLoggingOptions>().IsEnabled(LogEventLevel.Debug);
    }

    private static async Task<IHost> StartAsync(string host, ILogEventSink sink)
    {
        var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
        Action<RequestLoggingOptions> configure = host == "API_Gateway" ? GatewayRequestLog.Configure : RequestLog.Configure;
        return await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddSingleton(new DiagnosticContext(logger));
                    services.AddSingleton(TestRefusalTally.New());
                    services.AddRouting();
                    services.AddAuthLocalization();
                    services.AddErrorContract();
                    services.Configure<HttpsRedirectionOptions>(options => options.HttpsPort = 443);
                    services.AddCors(cors => cors.AddDefaultPolicy(policy => policy.WithOrigins(AppOrigin)));
                    services.AddRateLimiter(limiter =>
                    {
                        limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                        limiter.AddPolicy("once", _ => RateLimitPartition.GetFixedWindowLimiter("once", _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = 1,
                            Window = TimeSpan.FromHours(1),
                            QueueLimit = 0
                        }));
                    });
                })
                .Configure(app =>
                {
                    app.UseSerilogRequestLogging(options =>
                    {
                        configure(options);
                        options.Logger = logger;
                    });
                    app.UseAuthLocalization();
                    app.UseErrorContract();
                    app.UseHttpsRedirection();
                    app.UseRouting();
                    app.UseCors();
                    app.UseBrowserRequestBarrier(new BrowserRequestBarrierOptions
                    {
                        IsStatic = _ => false,
                        IsNavigableFromOtherSites = _ => false,
                        ClientNetwork = _ => "203.0.113.7",
                        Refuse = BrowserRequestBarrier.RecordRefusal,
                    });
                    // What a step before the limiter answers when it fails.
                    app.Use((context, next) => context.Request.Query["early"].ToString() switch
                    {
                        "fault" => throw new InvalidOperationException("a fault before the limiter"),
                        "unavailable" => Answer(context, StatusCodes.Status503ServiceUnavailable),
                        _ => next(context),
                    });
                    app.UseRateLimiter();
                    app.UseAdmittedRequests();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapGet("/ok", () => "ok");
                        endpoints.MapGet("/once", () => "ok").RequireRateLimiting("once");
                        // The limiter lets this through, and a limit behind it refuses.
                        endpoints.MapGet("/late", (HttpContext context) => RateLimitRejection.Refuse(
                            context, "Late", "argon2id", RateLimitAddress.Parse("203.0.113.7"), person: null, retryAfterSeconds: 1));
                        // At the gateway: the API behind it refused.
                        endpoints.MapGet("/passed-on", () => Results.StatusCode(StatusCodes.Status429TooManyRequests));
                        endpoints.MapGet("/fault", (HttpContext _) => { throw new InvalidOperationException("a fault"); });
                        endpoints.MapGet("/unavailable", () => Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
                    });
                }))
            .StartAsync();
    }

    private static Task Answer(HttpContext context, int status)
    {
        context.Response.StatusCode = status;
        return Task.CompletedTask;
    }

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
