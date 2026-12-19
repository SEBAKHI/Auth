using System.Text.RegularExpressions;
using API_Gateway.Forwarding;
using Auth.Shared.Http;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// T2-5 of OI-332 PR 2, E17: under EdgeTrust None, the API Gateway counts the requests that arrive carrying a
/// header a proxy adds, and every five minutes writes <c>edge.forwarded-headers-seen</c> with seen, total and
/// ratio: a Warning from half the requests on twenty or more, else Information. Deliberate break: the Warning
/// at 10 of 19; red. Review of #234: the seven headers of rule 5 as amended (R2-11), the five-minute cadence on a
/// clock the test moves and the registration under None alone (R2-2), and the ratio (R2-14). Deliberate breaks:
/// one of the three added headers not counted; the interval at four minutes; the reporter not registered; red.
/// </summary>
public sealed class ForwardedHeadersSeenTests
{
    private static HttpRequest Request(params string[] headers)
    {
        var context = new DefaultHttpContext();
        foreach (var header in headers)
        {
            context.Request.Headers[header] = "198.51.100.77";
        }

        return context.Request;
    }

    [Theory]
    [InlineData(10, 20, LogLevel.Warning)]
    [InlineData(20, 20, LogLevel.Warning)]
    [InlineData(10, 19, LogLevel.Information)]
    [InlineData(9, 20, LogLevel.Information)]
    [InlineData(0, 0, LogLevel.Information)]
    public void TheLevel_IsAWarningFromHalfTheRequests_OnceThereAreTwenty(long seen, long total, LogLevel level)
    {
        ForwardedHeadersSeen.LevelFor(seen, total).Should().Be(level);
    }

    /// <summary>The headers rule 5 lists, as amended in the review of #234 (R2-11): counted, never believed.</summary>
    private static readonly string[] SevenHeaders =
        ["X-Forwarded-For", "CF-Connecting-IP", "CF-Ray", "Via", "X-Real-IP", "True-Client-IP", "Forwarded"];

    public static TheoryData<string> TheSevenHeaders => [.. SevenHeaders];

    [Theory]
    [MemberData(nameof(TheSevenHeaders))]
    public void ARequestWithOneOfTheSevenHeaders_IsSeen(string header)
    {
        var counts = new ForwardedHeadersSeen();

        counts.Count(Request(header));

        counts.TakeCounts().Should().Be((1L, 1L), $"{header} is a header a proxy adds");
    }

    [Fact]
    public void TheHeadersCounted_AreTheSevenOfRuleFive()
    {
        ForwardedHeadersSeen.ProxyHeaders.Should().BeEquivalentTo(SevenHeaders);
        ForwardedHeadersSeen.ProxyHeaders.Should().Contain(ForwardedForProof.CoveredHeaderName);
    }

    [Fact]
    public void EveryRequestIsCounted_AndThoseWithAProxysHeaderAreSeen()
    {
        var counts = new ForwardedHeadersSeen();
        foreach (var header in new[] { "X-Forwarded-For", "CF-Connecting-IP", "CF-Ray", "Via" })
        {
            counts.Count(Request(header));
        }

        counts.Count(Request());
        counts.Count(Request("X-Correlation-ID"));

        counts.TakeCounts().Should().Be((4L, 6L));
        counts.TakeCounts().Should().Be((0L, 0L), "a report starts the counts again");
    }

    [Fact]
    public void TheReport_WritesItsLine_WithSeenTotalAndRatio()
    {
        var counts = new ForwardedHeadersSeen();
        for (var i = 0; i < 20; i++)
        {
            counts.Count(i < 10 ? Request("Via") : Request());
        }

        var log = new CapturingLogger<ForwardedHeadersSeenReporter>();
        new ForwardedHeadersSeenReporter(counts, TimeProvider.System, log).Report();

        var line = log.Entries.Should().ContainSingle().Which;
        line.Level.Should().Be(LogLevel.Warning);
        line.Message.Should().StartWith("edge.forwarded-headers-seen: 10 of 20 requests").And.Contain("EdgeTrust")
            .And.Contain("never from these requests", "any caller can send the headers, so the line never asks to trust their sources");
        line.Values.Should().Contain(["10", "20", "0.5"], "seen, total and their ratio");
    }

    [Fact]
    public async Task TheReporter_WritesOneLine_AfterFiveMinutes_AndNoneBefore()
    {
        var clock = new SteppingTimerClock(DateTimeOffset.Parse("2026-12-19T10:00:00Z"));
        var counts = new ForwardedHeadersSeen();
        counts.Count(Request("Via"));
        var log = new CapturingLogger<ForwardedHeadersSeenReporter>();
        using var reporter = new ForwardedHeadersSeenReporter(counts, clock, log);

        await reporter.StartAsync(CancellationToken.None);
        await WaitUntil(() => clock.PendingTimers > 0);
        // Five minutes written out, not read from the constant, so a shorter interval is caught.
        clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        await Task.Delay(100);
        log.Entries.Should().BeEmpty("five minutes have not passed");

        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitUntil(() => log.Entries.Count > 0);
        log.Entries.Should().ContainSingle().Which.Message.Should().StartWith("edge.forwarded-headers-seen: 1 of 1 requests");

        await reporter.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void OnlyModeNone_RegistersTheCountAndItsReporter()
    {
        var program = ProgramText.WithoutComments("API_Gateway");

        program.Should().MatchRegex(
            @"if \(edgeTrust\.Mode == EdgeTrustMode\.None\)\s*\{\s*" +
            @"builder\.Services\.AddSingleton<ForwardedHeadersSeen>\(\);\s*" +
            @"builder\.Services\.AddHostedService<ForwardedHeadersSeenReporter>\(\);\s*\}",
            "the count and its five-minute line exist where no proxy is believed");
        Regex.Matches(program, @"AddHostedService<ForwardedHeadersSeenReporter>\(\)").Count.Should().Be(1);
        Regex.Matches(program, @"AddSingleton<ForwardedHeadersSeen>\(\)").Count.Should().Be(1);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            DateTime.UtcNow.Should().BeBefore(deadline, "the reporter should have waited on its timer by now");
            await Task.Delay(10);
        }
    }
}
