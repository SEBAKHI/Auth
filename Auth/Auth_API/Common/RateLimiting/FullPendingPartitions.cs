using Auth.Domain.Interfaces.Repositories;
using Microsoft.Extensions.Caching.Memory;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// The partitions of pending authorization requests this instance found full (OI-326 PR E, R1), each for at
/// most one login window: a request from one of them is refused here, without counting in the database again.
/// </summary>
/// <remarks>
/// <para>
/// Why: R1 counts a partition's live pending requests in the statement that stores a new one, and a full /48
/// holds fifty times the ceiling. Without this, every further request from a full partition would count all of
/// them again, and once more for its refusal's wait, at the speed the gateway's general bucket lets through;
/// with it, the database is asked about a full partition at most once per login window, in each instance.
/// </para>
/// <para>
/// A partition is known full until the earlier of two moments: the expiry its refusal named, when a place
/// frees by itself, and one login window (<c>RateLimiting:LoginWindowSeconds</c>, the window R1's number is made
/// of) after it was found full. So a place a completed request freed is seen within one login window, and no
/// office whose sign-ins completed stays refused here longer. The refusal's wait stays the database's. Keyed by
/// the ceiling too, so a saved change of the number asks the database again. In memory, per instance, each
/// entry gone at its end. The entries are as many as the full partitions, which the database's ceilings bound:
/// a /48 holds at most fifty full networks, so an entry costs its creator a ceiling's worth of stored requests.
/// </para>
/// </remarks>
/// <param name="loginAllowance">The login policy's permits and window, read when a partition is found full.</param>
public sealed class FullPendingPartitions(Func<FixedWindowBudget> loginAllowance) : IDisposable
{
    private readonly MemoryCache _full = new(new MemoryCacheOptions());

    /// <summary>Remembers the layer <paramref name="refusal"/> found full, for at most one login window.</summary>
    public void Remember(PendingRequestCeiling ceiling, PendingRequestRefusal refusal, DateTime nowUtc)
    {
        var key = refusal.OnWideLayer ? WideKey(ceiling) : OwnKey(ceiling);
        var window = nowUtc.AddSeconds(loginAllowance().WindowSeconds);
        var until = refusal.RetryAtUtc < window ? refusal.RetryAtUtc : window;
        if (key is null || until <= nowUtc)
        {
            return;
        }

        // Relative to now, on the cache's own clock: the instant is the application's, which tests set.
        _full.Set(key, new Remembered(refusal.RetryAtUtc, until), new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = until - nowUtc });
    }

    /// <summary>
    /// The refusal a request counted in <paramref name="ceiling"/> gets without asking the database: its network
    /// first, as the database refuses, then its /48; null when neither is known full at <paramref name="nowUtc"/>.
    /// The wait is the database's.
    /// </summary>
    public PendingRequestRefusal? Of(PendingRequestCeiling ceiling, DateTime nowUtc)
    {
        if (_full.TryGetValue(OwnKey(ceiling), out Remembered own) && own.Until > nowUtc)
        {
            return new PendingRequestRefusal(own.RetryAtUtc, OnWideLayer: false);
        }

        return WideKey(ceiling) is { } wide && _full.TryGetValue(wide, out Remembered full) && full.Until > nowUtc
            ? new PendingRequestRefusal(full.RetryAtUtc, OnWideLayer: true)
            : null;
    }

    private static string OwnKey(PendingRequestCeiling ceiling) => $"{ceiling.Ceiling}|{ceiling.SourceKey}";

    private static string? WideKey(PendingRequestCeiling ceiling) =>
        ceiling.SourceWideKey is { } wide ? $"{ceiling.WideCeiling}|{wide}" : null;

    public void Dispose() => _full.Dispose();

    /// <summary>What a refusal found: the database's wait, and the moment this memory of it ends.</summary>
    private readonly record struct Remembered(DateTime RetryAtUtc, DateTime Until);
}
