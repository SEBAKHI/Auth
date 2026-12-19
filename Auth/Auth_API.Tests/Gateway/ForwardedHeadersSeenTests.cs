using API_Gateway.Forwarding;
using Auth_API.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// T2-5 of OI-332 PR 2, E17: under EdgeTrust None, the API Gateway counts the requests that arrive carrying a
/// header a proxy adds, and every five minutes writes <c>edge.forwarded-headers-seen</c> with seen, total and
/// ratio: a Warning from half the requests on twenty or more, else Information. Deliberate break: the Warning
/// at 10 of 19; red.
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
        line.Values.Should().Contain(["10", "20"]);
    }
}
