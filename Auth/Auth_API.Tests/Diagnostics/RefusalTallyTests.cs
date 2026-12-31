using System.Text.RegularExpressions;
using Auth.Shared.Diagnostics;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Diagnostics;

/// <summary>
/// What bounds the lines of refused requests (<see cref="RefusalTally"/>): the first of a kind and a client is written
/// by its caller, the rest of that minute are one line with their count, and a minute names at most
/// <see cref="RefusalTally.MaxNamed"/> clients.
/// </summary>
/// <remarks>
/// Deliberate breaks, each seen red here: the key without the client, and without the kind; the counts not written at
/// the minute's end; not written on disposal; the cap removed.
/// </remarks>
public sealed class RefusalTallyTests : IDisposable
{
    private const string Kind = "Rate limit refused by limiter login";
    private const string OtherKind = "Browser request refused by rule 2 (prefetch)";
    private const string Office = "client 203.0.113.7";
    private const string Elsewhere = "client 198.51.100.4";

    private readonly CapturingLogger<RefusalTally> _log = new();
    private readonly SteppingTimerClock _clock = new(DateTimeOffset.UnixEpoch);
    private readonly RefusalTally _tally;

    public RefusalTallyTests() => _tally = new RefusalTally(_clock, _log);

    public void Dispose() => _tally.Dispose();

    private IEnumerable<string> Lines => _log.Entries.Select(entry => entry.Message);

    [Fact]
    public void TheFirstIsItsCallersToWrite_AndAMinuteLaterOneLineCountsTheRest()
    {
        _tally.IsFirst(Kind, Office).Should().BeTrue("the first refusal is written at once");
        for (var i = 0; i < 4; i++)
        {
            _tally.IsFirst(Kind, Office).Should().BeFalse("the ones after it are counted");
        }

        _clock.Advance(RefusalTally.Interval - TimeSpan.FromSeconds(1));
        _log.Entries.Should().BeEmpty("the minute is not over");

        _clock.Advance(TimeSpan.FromSeconds(1));
        _log.Entries.Should().ContainSingle();
        _log.Entries[0].Level.Should().Be(LogLevel.Warning);
        _log.Entries[0].Message.Should().Be("Rate limit refused by limiter login: 4 more within a minute, client 203.0.113.7");
    }

    [Fact]
    public void OneRefusalAlone_WritesNoSecondLine_AndNoClockRunsAfterItsMinute()
    {
        _clock.PendingTimers.Should().Be(0, "nothing was refused yet");
        _tally.IsFirst(Kind, Office).Should().BeTrue();
        _clock.PendingTimers.Should().Be(1);

        _clock.Advance(RefusalTally.Interval);

        _log.Entries.Should().BeEmpty();
        _clock.PendingTimers.Should().Be(0);
    }

    [Fact]
    public void TheNextMinute_BeginsAnew()
    {
        _tally.IsFirst(Kind, Office);
        _tally.IsFirst(Kind, Office);
        _clock.Advance(RefusalTally.Interval);

        _tally.IsFirst(Kind, Office).Should().BeTrue("its first is written again");
        for (var i = 0; i < 2; i++)
        {
            _tally.IsFirst(Kind, Office).Should().BeFalse();
        }

        _clock.Advance(RefusalTally.Interval);
        Lines.Should().Equal($"{Kind}: 1 more within a minute, {Office}", $"{Kind}: 2 more within a minute, {Office}");
    }

    [Fact]
    public void KindsAndClients_AreCountedApart()
    {
        _tally.IsFirst(Kind, Office).Should().BeTrue();
        _tally.IsFirst(Kind, Elsewhere).Should().BeTrue("another client's first");
        _tally.IsFirst(OtherKind, Office).Should().BeTrue("another kind's first");
        _tally.IsFirst(Kind, Office);
        _tally.IsFirst(OtherKind, Office);
        _tally.IsFirst(OtherKind, Office);

        _clock.Advance(RefusalTally.Interval);

        Lines.Should().BeEquivalentTo($"{Kind}: 1 more within a minute, {Office}", $"{OtherKind}: 2 more within a minute, {Office}");
    }

    /// <summary>
    /// The bound: however many clients are refused in a minute, a hundred first lines at most, a hundred counts, and one
    /// more for each kind for everybody else. Nobody after the hundredth is lost, only unnamed, the first refusal too.
    /// </summary>
    [Fact]
    public void AboveAHundredNames_EverybodyElseIsCountedTogether_AndNobodyIsLost()
    {
        var first = Enumerable.Range(0, 250).Count(client => _tally.IsFirst(Kind, $"client {client}"));
        first.Should().Be(RefusalTally.MaxNamed).And.Be(100);

        _tally.IsFirst(Kind, "client 0").Should().BeFalse("a client named already keeps its name");
        _tally.IsFirst(OtherKind, "client 0").Should().BeFalse("a new kind of it is a new name, and the minute has no more");
        _clock.Advance(RefusalTally.Interval);

        Lines.Should().BeEquivalentTo(
            $"{Kind}: 1 more within a minute, client 0",
            $"{Kind}: 150 more within a minute, other clients",
            $"{OtherKind}: 1 more within a minute, other clients");
        _tally.IsFirst(Kind, "client 249").Should().BeTrue("the next minute names anew");
    }

    [Fact]
    public void WhatIsStillCounted_IsWrittenWhenTheHostStops()
    {
        _tally.IsFirst(Kind, Office);
        _tally.IsFirst(Kind, Office);

        _tally.Dispose();

        Lines.Should().Equal($"{Kind}: 1 more within a minute, {Office}");
        _clock.PendingTimers.Should().Be(0);
    }

    /// <summary>On the system's own timer, which the host's stop has ended: a last request still gets its answer.</summary>
    [Fact]
    public void ARefusalAfterTheHostStopped_IsAnsweredAsEver()
    {
        var tally = new RefusalTally(TimeProvider.System, _log);
        tally.Dispose();

        tally.IsFirst(Kind, Office).Should().BeTrue();
        tally.IsFirst(Kind, Office).Should().BeFalse();
        tally.Dispose();

        Lines.Should().Equal($"{Kind}: 1 more within a minute, {Office}");
    }

    /// <summary>
    /// From many threads, while minutes end: the first lines and the counts add up to the refusals. The work is fixed, so
    /// it ends by itself; the wait has a limit of its own.
    /// </summary>
    [Fact]
    public async Task FromManyThreads_FirstLinesAndCounts_AddUpToTheRefusals()
    {
        const int threads = 8;
        const int each = 5_000;
        long first = 0;

        var work = Enumerable.Range(0, threads).Select(thread => Task.Run(() =>
        {
            for (var i = 0; i < each; i++)
            {
                if (_tally.IsFirst(i % 2 == 0 ? Kind : OtherKind, $"client {(thread + i) % 130}"))
                {
                    Interlocked.Increment(ref first);
                }

                if (i % 1_000 == 0)
                {
                    _clock.Advance(RefusalTally.Interval);
                }
            }
        }));
        await Task.WhenAll(work).WaitAsync(TimeSpan.FromSeconds(60));
        _tally.Dispose();

        var counted = Lines.Sum(line => long.Parse(Regex.Match(line, @": (\d+) more within a minute, ").Groups[1].Value));
        (first + counted).Should().Be(threads * each);
    }

    /// <summary>
    /// One counter for the process, in both hosts: a counter of its own for each request would write every line.
    /// </summary>
    [Theory]
    [InlineData("Auth_API")]
    [InlineData("API_Gateway")]
    public void BothHosts_HaveOneCounter(string host) =>
        ProgramText.WithoutComments(host).Should().Contain("builder.Services.AddSingleton<RefusalTally>();")
            .And.NotContain("AddScoped<RefusalTally>").And.NotContain("AddTransient<RefusalTally>");
}
