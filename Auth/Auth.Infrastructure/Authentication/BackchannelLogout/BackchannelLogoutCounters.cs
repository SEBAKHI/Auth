using System.Collections.Concurrent;

namespace Auth.Infrastructure.Authentication.BackchannelLogout;

/// <summary>
/// What back-channel logout did for each application since the last summary (OI-155 PR B2,
/// owner decision D-B2-2 (a)): the record of delivery is a log line per attempt and one summary
/// line per application per minute, never an audit row.
/// </summary>
public sealed class BackchannelLogoutCounters
{
    /// <summary>The key of the notices whose application was not known when they were dropped.</summary>
    public static readonly Guid UnknownApplication = Guid.Empty;

    private readonly ConcurrentDictionary<Guid, Counts> _counts = new();
    private long _droppedSinceStart;

    /// <summary>A notice the receiver accepted.</summary>
    public void Delivered(Guid applicationId) => For(applicationId).Add(delivered: 1);

    /// <summary>A notice the receiver refused (a 4xx); not retried, or retried once after a 403.</summary>
    public void Refused(Guid applicationId) => For(applicationId).Add(refused: 1);

    /// <summary>A notice that could not be delivered: retries spent, a redirect, a refused address.</summary>
    public void Failed(Guid applicationId) => For(applicationId).Add(failed: 1);

    /// <summary>A notice dropped before any attempt: a full queue, or the switch off.</summary>
    /// <returns>How many notices were dropped since the process started.</returns>
    public long Dropped(Guid? applicationId)
    {
        For(applicationId ?? UnknownApplication).Add(dropped: 1);
        return Interlocked.Increment(ref _droppedSinceStart);
    }

    /// <summary>The counts since the last call, per application, with a count above zero; resets them.</summary>
    public IReadOnlyList<(Guid ApplicationId, long Delivered, long Refused, long Failed, long Dropped)> Drain()
    {
        var drained = new List<(Guid, long, long, long, long)>();
        foreach (var (applicationId, counts) in _counts)
        {
            var (delivered, refused, failed, dropped) = counts.TakeAll();
            if (delivered + refused + failed + dropped > 0)
            {
                drained.Add((applicationId, delivered, refused, failed, dropped));
            }
        }

        return drained;
    }

    private Counts For(Guid applicationId) => _counts.GetOrAdd(applicationId, _ => new Counts());

    private sealed class Counts
    {
        private long _delivered;
        private long _refused;
        private long _failed;
        private long _dropped;

        public void Add(long delivered = 0, long refused = 0, long failed = 0, long dropped = 0)
        {
            Interlocked.Add(ref _delivered, delivered);
            Interlocked.Add(ref _refused, refused);
            Interlocked.Add(ref _failed, failed);
            Interlocked.Add(ref _dropped, dropped);
        }

        public (long Delivered, long Refused, long Failed, long Dropped) TakeAll() => (
            Interlocked.Exchange(ref _delivered, 0),
            Interlocked.Exchange(ref _refused, 0),
            Interlocked.Exchange(ref _failed, 0),
            Interlocked.Exchange(ref _dropped, 0));
    }
}
