using Auth.Domain.Interfaces.Repositories;
using Microsoft.Extensions.Caching.Memory;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// The partitions of pending authorization requests this instance found full (OI-326 PR E, R1), each until its
/// first place frees: a request from one of them is refused here, without counting in the database again.
/// </summary>
/// <remarks>
/// <para>
/// Why: R1 counts a partition's live pending requests in the statement that stores a new one, and a full /48
/// holds fifty times the ceiling. Without this, every further request from a full partition would count all of
/// them again, and once more for its refusal's wait, at the speed the gateway's general bucket lets through;
/// with it, the database is asked about a full partition once per place that frees, in each instance.
/// </para>
/// <para>
/// A partition is known full until the expiry its refusal named, when the oldest request it counted expires:
/// the wait that refusal told its client. A completed request frees a place sooner, which the instance learns
/// at that expiry; at its ceiling, a network is refused either way. Keyed by the ceiling too, so a saved change
/// of the number asks the database again. In memory, per instance, each entry gone at its expiry. The entries
/// are as many as the full partitions, which the database's ceilings bound: a /48 holds at most fifty full
/// networks, so an entry costs its creator a ceiling's worth of stored requests.
/// </para>
/// </remarks>
public sealed class FullPendingPartitions : IDisposable
{
    private readonly MemoryCache _full = new(new MemoryCacheOptions());

    /// <summary>Remembers the layer <paramref name="refusal"/> found full, until its first place frees.</summary>
    public void Remember(PendingRequestCeiling ceiling, PendingRequestRefusal refusal, DateTime nowUtc)
    {
        var key = refusal.OnWideLayer ? WideKey(ceiling) : OwnKey(ceiling);
        if (key is null || refusal.RetryAtUtc <= nowUtc)
        {
            return;
        }

        // Relative to now, on the cache's own clock: the instant is the application's, which tests set.
        _full.Set(key, refusal.RetryAtUtc, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = refusal.RetryAtUtc - nowUtc });
    }

    /// <summary>
    /// The refusal a request counted in <paramref name="ceiling"/> gets without asking the database: its network
    /// first, as the database refuses, then its /48; null when neither is known full at <paramref name="nowUtc"/>.
    /// </summary>
    public PendingRequestRefusal? Of(PendingRequestCeiling ceiling, DateTime nowUtc)
    {
        if (_full.TryGetValue(OwnKey(ceiling), out DateTime own) && own > nowUtc)
        {
            return new PendingRequestRefusal(own, OnWideLayer: false);
        }

        return WideKey(ceiling) is { } wide && _full.TryGetValue(wide, out DateTime full) && full > nowUtc
            ? new PendingRequestRefusal(full, OnWideLayer: true)
            : null;
    }

    private static string OwnKey(PendingRequestCeiling ceiling) => $"{ceiling.Ceiling}|{ceiling.SourceKey}";

    private static string? WideKey(PendingRequestCeiling ceiling) =>
        ceiling.SourceWideKey is { } wide ? $"{ceiling.WideCeiling}|{wide}" : null;

    public void Dispose() => _full.Dispose();
}
