using Auth.Infrastructure.Security;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Security;

/// <summary>
/// Review of #234 (R2-7): the ten-minute window both the bot check's spike and the client-address share are read
/// over. A count stays in the sums while its minute is the current one or one of the nine before it, and leaves
/// them at the tenth; a bucket reused for a later minute starts again. Deliberate break: the oldest minute left out
/// of the sums; red.
/// </summary>
public sealed class TenMinuteCountsTests
{
    private readonly SteppingTimerClock _clock = new(DateTimeOffset.Parse("2026-12-19T10:00:30Z"));

    [Fact]
    public void ACountNineMinutesBack_IsInTheSums_AndAtTenItIsGone()
    {
        var counts = new TenMinuteCounts(_clock, width: 2);
        counts.Add(1, 1);

        _clock.Advance(TimeSpan.FromMinutes(9));
        counts.Sum().Should().Equal([1, 1], "10:00 is the oldest of the ten minutes at 10:09");

        _clock.Advance(TimeSpan.FromMinutes(1));
        counts.Sum().Should().Equal([0, 0], "10:00 is outside the ten minutes at 10:10");
        TenMinuteCounts.Window.Should().Be(TimeSpan.FromMinutes(10));
    }

    [Fact]
    public void EachCount_IsSummedApart_OverTheMinutesOfTheWindow()
    {
        var counts = new TenMinuteCounts(_clock, width: 3);
        counts.Add(1, 0, 1);
        _clock.Advance(TimeSpan.FromMinutes(4));
        counts.Add(1, 1, 0);
        counts.Add(1, 1, 0);

        counts.Sum().Should().Equal([3, 2, 1]);
    }

    [Fact]
    public void ABucketReusedForALaterMinute_StartsAgain()
    {
        var counts = new TenMinuteCounts(_clock, width: 1);
        counts.Add(5);

        _clock.Advance(TimeSpan.FromMinutes(10));
        counts.Add(1);

        counts.Sum().Should().Equal([1], "the bucket of 10:00 now holds 10:10 alone");
    }

    [Fact]
    public void AnAdditionOfAnotherWidth_IsRefused()
    {
        var counts = new TenMinuteCounts(_clock, width: 2);

        var add = () => counts.Add(1);

        add.Should().Throw<ArgumentOutOfRangeException>();
    }
}
