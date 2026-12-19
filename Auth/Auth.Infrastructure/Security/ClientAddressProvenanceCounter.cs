using Auth.Domain.Enums;

namespace Auth.Infrastructure.Security;

/// <summary>
/// How the client addresses the limits counted on were learned over the last ten minutes (OI-332 PR 2, IP8),
/// for the posture line <c>clientip.socket-share</c>.
/// </summary>
/// <remarks>
/// <para>
/// Fed where a policy that counts on the address reads it, never in the resolver: the resolver answers every
/// reader, the API Gateway's own settings poll and an internal endpoint included, and no limit counts those.
/// </para>
/// <para>
/// Ten one-minute buckets under a lock, as <c>BotDefenseVerdictCounts</c> keeps them, so the window's size does
/// not grow with the request rate. Per process, and lost with it.
/// </para>
/// </remarks>
public sealed class ClientAddressProvenanceCounter
{
    /// <summary>The window the share is read over.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    /// <summary>Fewer counted addresses than this in the window say nothing, as for the bot check's spike.</summary>
    public const int MinimumCounted = 20;

    private const int BucketCount = 10;

    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private readonly (long Minute, int Socket, int Total)[] _buckets = new (long, int, int)[BucketCount];

    public ClientAddressProvenanceCounter(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>Counts one address a limit counted on, and whether it came from the connection.</summary>
    public void Count(ClientAddressProvenance provenance)
    {
        var minute = Minute(_timeProvider.GetUtcNow());
        lock (_gate)
        {
            var index = (int)(minute % BucketCount);
            var bucket = _buckets[index];
            if (bucket.Minute != minute)
            {
                bucket = (minute, 0, 0);
            }

            _buckets[index] = (minute, bucket.Socket + (provenance == ClientAddressProvenance.Socket ? 1 : 0), bucket.Total + 1);
        }
    }

    /// <summary>The addresses counted in the last ten minutes (this one and the nine before it), and how many were the connection's.</summary>
    public (int Socket, int Total) LastTenMinutes()
    {
        var oldest = Minute(_timeProvider.GetUtcNow()) - (BucketCount - 1);
        lock (_gate)
        {
            var (socket, total) = (0, 0);
            foreach (var bucket in _buckets)
            {
                if (bucket.Total > 0 && bucket.Minute >= oldest)
                {
                    socket += bucket.Socket;
                    total += bucket.Total;
                }
            }

            return (socket, total);
        }
    }

    private static long Minute(DateTimeOffset at) => at.ToUnixTimeSeconds() / 60;
}
