using System.Globalization;
using System.Security.Cryptography;
using Auth.Infrastructure.BotDefense;
using Auth.Shared.Diagnostics;
using Auth_API.Common.Logging;
using Auth_API.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Context;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog.Formatting.Display;
using Serilog.Parsing;

namespace Auth_API.Tests.Diagnostics;

/// <summary>
/// An event stays on its own line in both hosts (<see cref="OneLineValues"/>, OI-288): whatever a value holds, the line
/// written through each output template the hosts ship is one physical line, and a value is no longer than
/// <see cref="OneLineValues.Longest"/>. What the start-up writes for an operator to copy keeps its text.
/// </summary>
/// <remarks>
/// Deliberate breaks, each seen red here: the enricher missing in one host (the pin); the cut removed; the start-up's
/// lines cleaned too.
/// </remarks>
public sealed class OneLineValuesTests
{
    /// <summary>What ends a line for one reader or another, or hides one: CR LF, NEL, the line separator, ESC.</summary>
    private const string SeveralLines = "a\r\na second line\u0085b\u2028c\u001b[2Kd";

    private static readonly char[] LineEnds = ['\r', '\n', '\u0085', '\u2028', '\u2029', '\u001b', '\v', '\f'];

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    /// <summary>Every output template a sink of either host ships with; a sink without one uses the library's own.</summary>
    public static TheoryData<string, string> ShippedTemplates()
    {
        const string libraryDefault = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}";
        var data = new TheoryData<string, string>();
        foreach (var host in new[] { "Auth_API", "API_Gateway" })
        {
            var settings = new ConfigurationBuilder()
                .AddJsonFile(Path.Combine(ApiSourceScan.SolutionDirectory(), host, "appsettings.json"))
                .Build();
            foreach (var sink in settings.GetSection("Serilog:WriteTo").GetChildren())
            {
                data.Add($"{host} {sink["Name"]}", sink["Args:outputTemplate"] ?? libraryDefault);
            }
        }

        return data;
    }

    [Fact]
    public void BothHostsTemplates_AreRead() => ShippedTemplates().Should().HaveCount(4, "a console and a file in each host");

    [Theory]
    [MemberData(nameof(ShippedTemplates))]
    public void AValueOfAnyText_StaysOnItsEventsLine(string sink, string template)
    {
        var written = Written(template, logger =>
        {
            logger.LogWarning("Unknown application {ClientId}", SeveralLines);
            logger.LogWarning("Several {Values}", new List<string> { "one", SeveralLines });
            logger.LogWarning("An object {@Value}", new { Name = SeveralLines, Inner = new { Name = SeveralLines } });
            // Two keys that read the same once cleaned: still one line, not an event the logger drops or leaves alone.
            logger.LogWarning("A table {Table}", new Dictionary<string, string> { [SeveralLines] = SeveralLines, [SeveralLines.Replace('\u2028', '\u2029')] = "b" });
        });

        written.Should().HaveCount(4, sink);
        foreach (var line in written)
        {
            line.Should().EndWith(Environment.NewLine);
            line.TrimEnd('\r', '\n').IndexOfAny(LineEnds).Should().Be(-1, "one physical line: {0}: {1}", sink, line);
            line.Should().Contain("a second line", "the text itself is still there to read");
        }

        written[0].Should().Contain("Unknown application a??a second line?b?c?[2Kd");
    }

    /// <summary>A value the log context adds is kept on the line too, where a message names it.</summary>
    [Fact]
    public void AValueOfTheLogContext_StaysOnItsEventsLine()
    {
        var sink = new CollectingSink();
        using (var logger = Logger(sink))
        using (LogContext.PushProperty("FromTheContext", SeveralLines))
        {
            logger.ForContext<OneLineValuesTests>().Write(new LogEvent(
                DateTimeOffset.UnixEpoch, LogEventLevel.Warning, null, new MessageTemplateParser().Parse("Context {FromTheContext}"), []));
        }

        var line = Render("{Message:lj}", sink.Events.Should().ContainSingle().Which);
        line.Should().StartWith("Context a??a second line");
        line.IndexOfAny(LineEnds).Should().Be(-1);
    }

    [Theory]
    [MemberData(nameof(ShippedTemplates))]
    public void ALongValue_IsCut_AndSaysSo(string sink, string template)
    {
        var written = Written(template, logger => logger.LogWarning("Value {Value}.", new string('x', 5_000)));

        written.Should().ContainSingle(sink).Which.Should().EndWith("Value " + new string('x', 1024) + "…." + Environment.NewLine);
    }

    [Fact]
    public void NumbersIdentifiersAndShortText_AreWrittenAsTheyAre()
    {
        var sink = new CollectingSink();
        var person = Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff");
        var at = new DateTime(2026, 12, 30, 10, 0, 0, DateTimeKind.Utc);
        var longest = new string('x', OneLineValues.Longest);

        Log(sink, logger => logger.LogInformation(
            "{Number} {Decimal} {Person} {At} {Flag} {Missing} {Text} {Longest}", 42, 1.5m, person, at, true, null, "محاولة · 试 {0}", longest));

        var properties = sink.Events.Should().ContainSingle().Which.Properties;
        Value("Number").Should().Be(42);
        Value("Decimal").Should().Be(1.5m);
        Value("Person").Should().Be(person);
        Value("At").Should().Be(at);
        Value("Flag").Should().Be(true);
        Value("Missing").Should().BeNull();
        Value("Text").Should().Be("محاولة · 试 {0}");
        Value("Longest").Should().Be(longest, "a value of exactly the longest length is whole");

        object? Value(string name) => ((ScalarValue)properties[name]).Value;
    }

    /// <summary>
    /// The start-up's own events name no source (the static logger of Program.cs and of each host's StartupStep): an
    /// operator copies a public key from one, and reads a warning of several lines in another.
    /// </summary>
    [Theory]
    [MemberData(nameof(ShippedTemplates))]
    public void WhatTheStartUpWrites_KeepsItsText(string sink, string template)
    {
        using var rsa = RSA.Create(2048);
        var publicKey = rsa.ExportSubjectPublicKeyInfoPem();
        const string warning = "The keys were made again:\n  1. sign in again\n  2. read the guide\r\n";
        var events = new CollectingSink();
        using (var logger = Logger(events))
        {
            logger.Information("Public key:\n{PublicKey}", publicKey);
            logger.Warning("{Warning}", warning);
        }

        var written = events.Events.Select(logged => Render(template, logged)).ToList();

        written.Should().HaveCount(2, sink);
        written[1].Should().Contain(warning);
        using var copied = RSA.Create();
        copied.ImportFromPem(written[0].AsSpan(written[0].IndexOf("-----BEGIN", StringComparison.Ordinal)));
        copied.ExportSubjectPublicKeyInfoPem().Should().Be(publicKey);
    }

    /// <summary>The verdict file is a logger behind the host's, so what reaches it is on one line too.</summary>
    [Fact]
    public void TheVerdictFile_GetsTheSameEvents()
    {
        var verdicts = new CollectingSink();
        using (var logger = Configuration().WriteBotVerdictFile(sink => sink.Sink(verdicts)).CreateLogger())
        {
            logger.ForContext<BotDefenseVerdictRecorder>().Information(
                BotDefenseVerdictRecorder.Template, "login", "Passed", "Monitor", SeveralLines, SeveralLines, "-", 1, 140);
        }

        var line = Render("{Message:lj}", verdicts.Events.Should().ContainSingle().Which);
        line.IndexOfAny(LineEnds).Should().Be(-1);
    }

    /// <summary>
    /// Both hosts carry it, after the log context, so a value the context adds is on the line too; and the API's verdict
    /// file, a logger of its own behind the host's, comes with the host's enrichers.
    /// </summary>
    [Theory]
    [InlineData("Auth_API")]
    [InlineData("API_Gateway")]
    public void BothHostsLoggers_CarryIt_AfterTheLogContext(string host)
    {
        var program = ProgramText.WithoutComments(host);
        var from = program.IndexOf("= new LoggerConfiguration()", StringComparison.Ordinal);
        var to = program.IndexOf(".CreateLogger();", StringComparison.Ordinal);
        from.Should().BePositive();
        to.Should().BeGreaterThan(from);
        var logger = program[from..to];

        var context = logger.IndexOf(".Enrich.FromLogContext()", StringComparison.Ordinal);
        context.Should().BePositive();
        logger.IndexOf(".Enrich.With<OneLineValues>()", StringComparison.Ordinal).Should().BeGreaterThan(context);
    }

    /// <summary>A host's logger, in the order of its Program.cs.</summary>
    private static LoggerConfiguration Configuration() => new LoggerConfiguration()
        .MinimumLevel.Verbose()
        .Enrich.FromLogContext()
        .Enrich.With<OneLineValues>();

    private static Logger Logger(ILogEventSink sink) => Configuration().WriteTo.Sink(sink).CreateLogger();

    /// <summary>What <paramref name="write"/> logs as a class does, through the hosts' provider, which names its source.</summary>
    private static void Log(ILogEventSink sink, Action<Microsoft.Extensions.Logging.ILogger> write)
    {
        using var logger = Logger(sink);
        using var factory = new SerilogLoggerFactory(logger);
        write(factory.CreateLogger<OneLineValuesTests>());
    }

    private static List<string> Written(string template, Action<Microsoft.Extensions.Logging.ILogger> write)
    {
        var sink = new CollectingSink();
        Log(sink, write);
        return sink.Events.ConvertAll(logged => Render(template, logged));
    }

    private static string Render(string template, LogEvent logged)
    {
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        new MessageTemplateTextFormatter(template, CultureInfo.InvariantCulture).Format(logged, text);
        return text.ToString();
    }
}
