using System.Collections.Concurrent;

namespace Auth.Infrastructure.Authentication.BackchannelLogout;

/// <summary>
/// What back-channel logout did for each application since the last summary (OI-155 PR B2,
/// owner decision D-B2-2 (a)): the record of delivery is a log line per attempt and one summary
/// line per application per minute, never an audit row.
/// </summary>
/// <remarks>
/// A state that repeats for every notice (the switch off, a full queue, an application no longer
/// registered) is logged once per summary interval, not once per notice (review F5): the caller
/// asks <see cref="FirstThisInterval"/>, and the summary line carries the count.
/// </remarks>
public sealed class BackchannelLogoutCounters
{
    /// <summary>The key of the notices whose application was not known when they were counted.</summary>
    public static readonly Guid UnknownApplication = Guid.Empty;

    /// <summary>The states <see cref="FirstThisInterval"/> is asked about.</summary>
    public static class Kinds
    {
        /// <summary>The switch is off; asked once for every application together.</summary>
        public const string SwitchedOff = "switched-off";

        /// <summary>The queue was full when a path wrote to it.</summary>
        public const string QueueFull = "queue-full";

        /// <summary>The application's lane already held as many waiting notices as it may.</summary>
        public const string LaneFull = "lane-full";

        /// <summary>The application was switched off, deleted or cleared its address while a notice waited.</summary>
        public const string NoLongerRegistered = "no-longer-registered";
    }

    private readonly ConcurrentDictionary<Guid, Counts> _counts = new();
    private readonly ConcurrentDictionary<(string Kind, Guid ApplicationId), byte> _loggedThisInterval = new();
    private long _droppedSinceStart;
    private long _skippedSinceStart;

    /// <summary>A notice the receiver accepted.</summary>
    public void Delivered(Guid applicationId) => For(applicationId).Add(delivered: 1);

    /// <summary>A notice the receiver refused (a 4xx); not retried, or retried once after a 403.</summary>
    public void Refused(Guid applicationId) => For(applicationId).Add(refused: 1);

    /// <summary>A notice that could not be delivered: retries spent, a redirect, a refused address.</summary>
    public void Failed(Guid applicationId) => For(applicationId).Add(failed: 1);

    /// <summary>A notice lost to a limit: a full queue, a full lane, or a token that could not be signed.</summary>
    /// <returns>How many notices were dropped since the process started.</returns>
    public long Dropped(Guid? applicationId)
    {
        For(applicationId ?? UnknownApplication).Add(dropped: 1);
        return Interlocked.Increment(ref _droppedSinceStart);
    }

    /// <summary>
    /// A notice not sent on purpose: the switch is off, or its application was switched off,
    /// deleted or cleared its address while the notice waited. Not a loss, so not counted as dropped.
    /// </summary>
    public void Skipped(Guid? applicationId)
    {
        For(applicationId ?? UnknownApplication).Add(skipped: 1);
        Interlocked.Increment(ref _skippedSinceStart);
    }

    /// <summary>How many notices were skipped since the process started.</summary>
    public long SkippedSinceStart => Interlocked.Read(ref _skippedSinceStart);

    /// <summary>
    /// Whether <paramref name="kind"/> happens for the first time for this application since the
    /// last summary: the caller writes its line only then.
    /// </summary>
    public bool FirstThisInterval(string kind, Guid? applicationId) =>
        _loggedThisInterval.TryAdd((kind, applicationId ?? UnknownApplication), 0) || true;

    /// <summary>
    /// The counts since the last call, per application, with a count above zero; resets them, and
    /// starts a new interval for <see cref="FirstThisInterval"/>.
    /// </summary>
    public IReadOnlyList<(Guid ApplicationId, long Delivered, long Refused, long Failed, long Dropped, long Skipped)> Drain()
    {
        _loggedThisInterval.Clear();

        var drained = new List<(Guid, long, long, long, long, long)>();
        foreach (var (applicationId, counts) in _counts)
        {
            var (delivered, refused, failed, dropped, skipped) = counts.TakeAll();
            if (delivered + refused + failed + dropped + skipped > 0)
            {
                drained.Add((applicationId, delivered, refused, failed, dropped, skipped));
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
        private long _skipped;

        public void Add(long delivered = 0, long refused = 0, long failed = 0, long dropped = 0, long skipped = 0)
        {
            Interlocked.Add(ref _delivered, delivered);
            Interlocked.Add(ref _refused, refused);
            Interlocked.Add(ref _failed, failed);
            Interlocked.Add(ref _dropped, dropped);
            Interlocked.Add(ref _skipped, skipped);
        }

        public (long Delivered, long Refused, long Failed, long Dropped, long Skipped) TakeAll() => (
            Interlocked.Exchange(ref _delivered, 0),
            Interlocked.Exchange(ref _refused, 0),
            Interlocked.Exchange(ref _failed, 0),
            Interlocked.Exchange(ref _dropped, 0),
            Interlocked.Exchange(ref _skipped, 0));
    }
}
