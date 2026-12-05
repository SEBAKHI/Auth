using System.Collections.Concurrent;

namespace Auth_API.Modules.AuditLog;

/// <summary>
/// Which (session, target) pairs of the token-exchange grant were already audited (OI-293, plan
/// §4 item 3): an acting server exchanges a person's token every few minutes for as long as the
/// person works, and the audit keeps the first exchange of each session into each application,
/// not every one.
/// </summary>
/// <remarks>
/// In process memory, bounded in size and age (OI-293 P2b, D3). Losing an entry, by a restart, a
/// second API instance or its age, only writes one more audit row. A full record audits anyway:
/// it never drops a first exchange to make room. Each entry is about 64 bytes, so the bound holds
/// the record to a few megabytes; exchanges adding pairs at the same instant may pass it by as
/// many entries as there are of them.
/// </remarks>
public sealed class TokenExchangeAuditRecord
{
    /// <summary>The most pairs kept at once.</summary>
    public const int MaxEntries = 50_000;

    /// <summary>How long a pair is remembered; after it, its next exchange is audited again.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromHours(12);

    private const int SweepEvery = 1024;

    /// <summary>While full, how often at most the record looks for aged entries to drop.</summary>
    private static readonly TimeSpan FullSweepInterval = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<(Guid SessionId, Guid TargetApplicationId), DateTimeOffset> _audited = new();
    private readonly TimeProvider _clock;
    private int _count;
    private int _recorded;
    private long _lastFullSweepTicks;

    public TokenExchangeAuditRecord(TimeProvider clock)
    {
        _clock = clock;
    }

    /// <summary>
    /// True when this exchange is to be audited: the first of its session into its target within
    /// <see cref="KeptFor"/>, or any exchange while the record is full. Of two exchanges of one
    /// pair at the same moment, one is audited.
    /// </summary>
    public bool ShouldAudit(Guid sessionId, Guid targetApplicationId)
    {
        var now = _clock.GetUtcNow();
        var key = (sessionId, targetApplicationId);
        if (_audited.TryGetValue(key, out var auditedAt))
        {
            // Remembered: audited already, unless the entry aged out; then whoever renews it audits.
            return now - auditedAt >= KeptFor && _audited.TryUpdate(key, now, auditedAt);
        }

        if (Interlocked.Increment(ref _recorded) % SweepEvery == 0)
        {
            Sweep(now);
        }

        if (Volatile.Read(ref _count) >= MaxEntries && !SweepWhileFull(now))
        {
            // Full, and nothing aged out: audit anyway and remember nothing.
            return true;
        }

        // The exchange that records the pair audits it.
        if (!_audited.TryAdd(key, now))
        {
            return false;
        }

        Interlocked.Increment(ref _count);
        return true;
    }

    /// <summary>
    /// Forgets the pair, so its next exchange is audited: the audit row of this one was not
    /// written.
    /// </summary>
    public void Forget(Guid sessionId, Guid targetApplicationId)
    {
        if (_audited.TryRemove((sessionId, targetApplicationId), out _))
        {
            Interlocked.Decrement(ref _count);
        }
    }

    /// <summary>
    /// While full, drops the aged entries at most once per <see cref="FullSweepInterval"/>, so a
    /// full record does not walk every entry on every new pair. True when there is room after it.
    /// </summary>
    private bool SweepWhileFull(DateTimeOffset now)
    {
        var last = Interlocked.Read(ref _lastFullSweepTicks);
        if (now.UtcTicks - last >= FullSweepInterval.Ticks
            && Interlocked.CompareExchange(ref _lastFullSweepTicks, now.UtcTicks, last) == last)
        {
            Sweep(now);
        }

        return Volatile.Read(ref _count) < MaxEntries;
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach (var (key, auditedAt) in _audited)
        {
            // Only the entry as read: one renewed meanwhile stays.
            if (now - auditedAt >= KeptFor && _audited.TryRemove(new KeyValuePair<(Guid, Guid), DateTimeOffset>(key, auditedAt)))
            {
                Interlocked.Decrement(ref _count);
            }
        }
    }
}
