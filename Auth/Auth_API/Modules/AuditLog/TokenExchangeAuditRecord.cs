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
/// the record to a few megabytes.
/// </remarks>
public sealed class TokenExchangeAuditRecord
{
    /// <summary>The most pairs kept at once.</summary>
    public const int MaxEntries = 50_000;

    /// <summary>How long a pair is remembered; after it, its next exchange is audited again.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromHours(12);

    private const int SweepEvery = 1024;

    private readonly ConcurrentDictionary<(Guid SessionId, Guid TargetApplicationId), DateTimeOffset> _audited = new();
    private readonly TimeProvider _clock;
    private int _recorded;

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

        if (Interlocked.Increment(ref _recorded) % SweepEvery == 0 || _audited.Count >= MaxEntries)
        {
            Sweep(now);
        }

        // Full: audit anyway and remember nothing. Otherwise the exchange that records the pair
        // audits it.
        return _audited.Count >= MaxEntries || _audited.TryAdd(key, now);
    }

    /// <summary>
    /// Forgets the pair, so its next exchange is audited: the audit row of this one was not
    /// written.
    /// </summary>
    public void Forget(Guid sessionId, Guid targetApplicationId) =>
        _audited.TryRemove((sessionId, targetApplicationId), out _);

    private void Sweep(DateTimeOffset now)
    {
        foreach (var (key, auditedAt) in _audited)
        {
            if (now - auditedAt >= KeptFor)
            {
                _audited.TryRemove(key, out _);
            }
        }
    }
}
