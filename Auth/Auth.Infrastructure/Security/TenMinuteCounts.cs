namespace Auth.Infrastructure.Security;

/// <summary>
/// Counts over the last ten minutes, kept as ten one-minute buckets under a lock: the window's size never grows with
/// the request rate, so a flood costs a few additions, never a longer queue to walk. The one window of
/// <c>BotDefenseVerdictCounts</c> and <see cref="ClientAddressProvenanceCounter"/> (review of #234, R2-7). Per
/// process, and lost with it.
/// </summary>
public sealed class TenMinuteCounts
{
    /// <summary>The window the sums cover: the current minute and the nine before it.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(BucketCount);

    private const int BucketCount = 10;

    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private readonly long[] _minutes = new long[BucketCount];
    private readonly int[][] _counts;

    /// <param name="timeProvider">The clock the minutes are read from.</param>
    /// <param name="width">How many counts each minute keeps, side by side.</param>
    public TenMinuteCounts(TimeProvider timeProvider, int width)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        _timeProvider = timeProvider;
        _counts = new int[BucketCount][];
        for (var bucket = 0; bucket < BucketCount; bucket++)
        {
            _counts[bucket] = new int[width];
        }
    }

    /// <summary>Adds one increment to each count of the current minute, in the order the counts were declared.</summary>
    public void Add(params ReadOnlySpan<int> increments)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(increments.Length, _counts[0].Length);
        var minute = Minute(_timeProvider.GetUtcNow());
        lock (_gate)
        {
            // A bucket last used ten or more minutes ago starts again for this minute.
            var bucket = (int)(minute % BucketCount);
            if (_minutes[bucket] != minute)
            {
                _minutes[bucket] = minute;
                Array.Clear(_counts[bucket]);
            }

            for (var count = 0; count < increments.Length; count++)
            {
                _counts[bucket][count] += increments[count];
            }
        }
    }

    /// <summary>Each count summed over the current minute and the nine before it.</summary>
    public int[] Sum()
    {
        var oldest = Minute(_timeProvider.GetUtcNow()) - (BucketCount - 1);
        lock (_gate)
        {
            var sums = new int[_counts[0].Length];
            for (var bucket = 0; bucket < BucketCount; bucket++)
            {
                if (_minutes[bucket] >= oldest)
                {
                    for (var count = 0; count < sums.Length; count++)
                    {
                        sums[count] += _counts[bucket][count];
                    }
                }
            }

            return sums;
        }
    }

    private static long Minute(DateTimeOffset at) => at.ToUnixTimeSeconds() / 60;
}
