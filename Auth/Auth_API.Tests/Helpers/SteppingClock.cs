namespace Auth_API.Tests.Helpers;

/// <summary>
/// A clock that stands still until a test moves it. Its monotonic count and its wall time move
/// together, unless the test steps the wall clock alone.
/// </summary>
internal sealed class SteppingClock : TimeProvider
{
    private long _elapsedTicks;
    private DateTimeOffset _wall = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _wall;

    public override long GetTimestamp() => _elapsedTicks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>Time passes: both clocks move.</summary>
    public void Advance(TimeSpan by)
    {
        _elapsedTicks += by.Ticks;
        _wall += by;
    }

    /// <summary>The wall clock alone jumps, and no time passes.</summary>
    public void StepWallClock(TimeSpan by) => _wall += by;
}
