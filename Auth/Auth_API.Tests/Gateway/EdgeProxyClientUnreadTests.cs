using System.Text.RegularExpressions;
using API_Gateway.Forwarding;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// T2-13 of OI-332 PR 2 (decided 2026-12-19, R2-23): under EdgeTrust TrustedProxies, the API Gateway counts the
/// requests from the proxy's networks whose client it did not believe, by reason, and every five minutes writes
/// <c>edge.proxy-client-unread</c>: a Warning from half the requests on twenty or more, else Information. Registered
/// under TrustedProxies alone. Deliberate break: the Warning at 10 of 19; red.
/// </summary>
public sealed class EdgeProxyClientUnreadTests
{
    [Theory]
    [InlineData(10, 20, LogLevel.Warning)]
    [InlineData(20, 20, LogLevel.Warning)]
    [InlineData(10, 19, LogLevel.Information)]
    [InlineData(9, 20, LogLevel.Information)]
    [InlineData(0, 0, LogLevel.Information)]
    public void TheLevel_IsAWarningFromHalfTheRequests_OnceThereAreTwenty(long unread, long total, LogLevel level)
    {
        EdgeProxyClientUnread.LevelFor(unread, total).Should().Be(level);
    }

    [Fact]
    public void EveryReasonIsCounted_AndAReportStartsTheCountsAgain()
    {
        var counts = new EdgeProxyClientUnread();
        foreach (var reason in Enum.GetValues<EdgeClientUnread>())
        {
            counts.Count(reason);
        }

        counts.Count(null);

        var (total, unread) = counts.TakeCounts();
        total.Should().Be(7);
        unread.Should().HaveCount(6).And.OnlyContain(pair => pair.Value == 1);

        var (again, none) = counts.TakeCounts();
        again.Should().Be(0);
        none.Values.Should().OnlyContain(count => count == 0);
    }

    [Fact]
    public void TheReport_WritesItsLine_WithEachReason()
    {
        var counts = new EdgeProxyClientUnread();
        for (var i = 0; i < 20; i++)
        {
            counts.Count(i switch
            {
                < 4 => EdgeClientUnread.ProofMissing,
                < 7 => EdgeClientUnread.ProofWrong,
                < 8 => EdgeClientUnread.HeaderMissing,
                < 9 => EdgeClientUnread.HeaderUnreadable,
                9 => EdgeClientUnread.ClientReserved,
                _ => null,
            });
        }

        var log = new CapturingLogger<EdgeProxyClientUnreadReporter>();
        new EdgeProxyClientUnreadReporter(counts, TimeProvider.System, log).Report();

        var line = log.Entries.Should().ContainSingle().Which;
        line.Level.Should().Be(LogLevel.Warning, "10 of 20 kept the proxy's address");
        line.Message.Should().StartWith("edge.proxy-client-unread: 10 of 20 requests from the proxy's networks")
            .And.Contain("proof missing 4, proof wrong 3, header missing 1, header unreadable 1")
            .And.Contain("client inside the proxy's networks 0, client in a reserved range 1")
            .And.Contain("Gateway:EdgeSecret").And.Contain("EdgeTrust:ClientIpHeader");
        line.Values.Should().StartWith(["10", "20", "0.5"], "unread, total and their ratio");
    }

    [Fact]
    public async Task TheReporter_WritesOneLine_AfterFiveMinutes_AndNoneBefore()
    {
        var clock = new SteppingTimerClock(DateTimeOffset.Parse("2026-12-19T10:00:00Z"));
        var counts = new EdgeProxyClientUnread();
        counts.Count(EdgeClientUnread.ProofMissing);
        var log = new CapturingLogger<EdgeProxyClientUnreadReporter>();
        using var reporter = new EdgeProxyClientUnreadReporter(counts, clock, log);

        await reporter.StartAsync(CancellationToken.None);
        await WaitUntil(() => clock.PendingTimers > 0);
        // Five minutes written out, not read from the constant, so a shorter interval is caught.
        clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        await Task.Delay(100);
        log.Entries.Should().BeEmpty("five minutes have not passed");

        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitUntil(() => log.Entries.Count > 0);
        log.Entries.Should().ContainSingle().Which.Message.Should().StartWith("edge.proxy-client-unread: 1 of 1 requests");

        await reporter.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void OnlyTrustedProxies_RegistersTheBeliefTheCountAndItsReporter()
    {
        var program = ProgramText.WithoutComments("API_Gateway");

        program.Should().MatchRegex(
            @"if \(edgeTrust\.Mode == EdgeTrustMode\.None\)\s*\{\s*" +
            @"builder\.Services\.AddSingleton<ForwardedHeadersSeen>\(\);\s*" +
            @"builder\.Services\.AddHostedService<ForwardedHeadersSeenReporter>\(\);\s*\}\s*" +
            @"else\s*\{\s*" +
            @"builder\.Services\.AddSingleton<EdgeClientResolver>\(\);\s*" +
            @"builder\.Services\.AddSingleton<EdgeProxyClientUnread>\(\);\s*" +
            @"builder\.Services\.AddHostedService<EdgeProxyClientUnreadReporter>\(\);",
            "the belief, its count and its five-minute line exist where a proxy is believed");
        Regex.Matches(program, @"AddHostedService<EdgeProxyClientUnreadReporter>\(\)").Count.Should().Be(1);
        Regex.Matches(program, @"AddSingleton<EdgeProxyClientUnread>\(\)").Count.Should().Be(1);
        Regex.Matches(program, @"AddSingleton<EdgeClientResolver>\(\)").Count.Should().Be(1);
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
