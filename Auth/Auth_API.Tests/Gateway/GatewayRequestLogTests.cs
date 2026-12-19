using System.Globalization;
using System.Net;
using API_Gateway;
using API_Gateway.Forwarding;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Hosting;
using Serilog.Formatting.Display;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// Review of #234 (R2-29): the gateway's request-log line names the client each request was counted on, and, for a
/// client a proxy named and the gateway believed, that proxy. Both shipped sinks render the message alone
/// (<c>{Message:lj}</c>), so the line is rendered here through their own output templates, read from the shipped
/// Serilog section, after the framework's request-logging middleware wrote it with the gateway's options. Deliberate
/// break: the proxy not rendered; red.
/// </summary>
public sealed class GatewayRequestLogTests
{
    private const string Client = "203.0.113.7";
    private const string Proxy = "198.51.100.10";

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    /// <summary>The output template of each sink the gateway ships.</summary>
    private static IReadOnlyList<string> ShippedOutputTemplates()
    {
        var settings = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(ApiSourceScan.SolutionDirectory(), "API_Gateway", "appsettings.json"))
            .Build();
        return settings.GetSection("Serilog:WriteTo").GetChildren()
            .Select(sink => sink["Args:outputTemplate"])
            .OfType<string>()
            .ToList();
    }

    /// <summary>The line the request log writes for one request, rendered through each shipped template.</summary>
    private static async Task<IReadOnlyList<string>> LoggedLines(string socket, EdgePeer? edgePeer)
    {
        var sink = new CollectingSink();
        var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
        var services = new ServiceCollection().AddSingleton(new DiagnosticContext(logger)).BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        app.UseSerilogRequestLogging(options =>
        {
            GatewayRequestLog.Configure(options);
            options.Logger = logger;
        });
        app.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext { RequestServices = services };
        context.Connection.RemoteIpAddress = IPAddress.Parse(socket);
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/v1/health";
        if (edgePeer is not null)
        {
            context.Features.Set(edgePeer);
        }

        await app.Build()(context);

        var logged = sink.Events.Should().ContainSingle("the request log writes one line per request").Which;
        return ShippedOutputTemplates()
            .Select(template =>
            {
                using var text = new StringWriter(CultureInfo.InvariantCulture);
                new MessageTemplateTextFormatter(template, CultureInfo.InvariantCulture).Format(logged, text);
                return text.ToString();
            })
            .ToList();
    }

    [Fact]
    public void BothShippedSinks_RenderTheMessageAlone()
    {
        // The reason the line must carry the addresses itself: neither template renders the event's properties.
        ShippedOutputTemplates().Should().HaveCount(2).And.OnlyContain(template =>
            template.Contains("{Message:lj}", StringComparison.Ordinal)
            && !template.Contains("{Properties", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ABelievedClient_IsLoggedWithTheProxyItCameThrough()
    {
        var lines = await LoggedLines(Client, new EdgePeer(IPAddress.Parse(Proxy)));

        lines.Should().HaveCount(2).And.OnlyContain(line =>
            line.Contains("HTTP GET /api/v1/health responded 200 in ", StringComparison.Ordinal)
            && line.Contains($" ms for {Client} through the proxy {Proxy}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EveryOtherRequest_IsLoggedWithTheAddressItWasCountedOn_AndNoProxy()
    {
        var lines = await LoggedLines(Proxy, edgePeer: null);

        lines.Should().HaveCount(2).And.OnlyContain(line =>
            line.Contains($" ms for {Proxy}", StringComparison.Ordinal)
            && !line.Contains("through the proxy", StringComparison.Ordinal)
            && !line.Contains("{ThroughProxy}", StringComparison.Ordinal));
    }
}
