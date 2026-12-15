using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using Auth.Application.Interfaces;
using Auth.Shared.RateLimiting;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// The sign-in page's passkey lookups one network may have unanswered in a window (OI-326 B2): a
/// lookup that the account it asked about did not follow with a sign-in from the same network.
/// Sized by the <c>passkey-lookup</c> policy's own numbers. Counted on the client's network, an
/// IPv4 address or an IPv6 /64, whose /48 has an allowance of its own at
/// <see cref="RateLimitWideLayer.Factor"/> times this one.
/// </summary>
/// <remarks>
/// <para>
/// A lookup takes a place when it arrives, before the rate limiter and the database. When the
/// address it asked about belongs to an account, the lookup says so
/// (<see cref="IPasskeyLookupAllowance.AccountAsked"/>), and a sign-in of that account from the
/// same network within the window gives one such place back, whatever the method: the sign-in's
/// own success mark does it (<see cref="SignInAttemptContext"/>). A lookup for an address that no
/// account has never gets its place back, nor does one that a sign-in from another network, or a
/// sign-in of another account, followed.
/// </para>
/// <para>
/// So the people behind one office address, each looking up their own address and signing in,
/// never fill it, while a stranger asking about addresses they cannot sign in to fills it at the
/// policy's number, in the policy's window, and is then refused with the limiter's own answer.
/// Before this, every lookup counted, and a busy office spent the allowance on lookups that a
/// sign-in followed.
/// </para>
/// <para>
/// What it remembers: per window of each network, how many places are taken; and per network and
/// account, the lookups that wait for a sign-in, each with the windows it took from. The account is
/// held as its sign-in proof's key, never as the address that was asked about. Counters are atomic, nothing is locked across
/// a request, and every entry ends with its window, timed on the monotonic clock as the
/// framework's own limiters are, so a step of the wall clock neither stretches nor cuts one. A
/// lookup the /48 refuses is refused before its network's window is touched, and leaves none
/// behind. One reading of the allowance per lookup: its
/// numbers are in every key, so a window is only compared with the reading that opened it, and a
/// sign-in gives back to the very windows its lookup took from.
/// </para>
/// </remarks>
public sealed class PasskeyLookupAllowance
{
    private readonly ConcurrentDictionary<string, LookupWindow> _windows = new();
    private readonly ConcurrentDictionary<(string Network, string Account), AskedLookup> _asked = new();
    private readonly Func<int> _settingsVersion;
    private readonly Func<FixedWindowBudget> _allowance;
    private readonly TimeProvider _clock;
    private long _nextSweep;

    /// <param name="settingsVersion">The system settings version, stamped into every key.</param>
    /// <param name="allowance">The allowance per network, the <c>passkey-lookup</c> policy's numbers, read once per lookup.</param>
    /// <param name="clock">The clock whose monotonic count windows end by; the system's when omitted.</param>
    public PasskeyLookupAllowance(Func<int> settingsVersion, Func<FixedWindowBudget> allowance, TimeProvider? clock = null)
    {
        _settingsVersion = settingsVersion;
        _allowance = allowance;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>A place for one lookup from <paramref name="clientAddress"/>, or a refusal when a layer has none left.</summary>
    public PasskeyLookupAdmission TryTake(RateLimitAddress clientAddress)
    {
        var subject = RateLimitSubject.Address(clientAddress);
        var allowance = _allowance();
        var prefix = $"v{_settingsVersion()}:{allowance.PermitLimit}/{allowance.WindowSeconds}:";
        var wait = TimeSpan.FromSeconds(allowance.WindowSeconds);
        var length = allowance.WindowSeconds * _clock.TimestampFrequency;
        var now = _clock.GetTimestamp();
        SweepEnded(now, length);

        // The /48 first, as the layered limiters do: a lookup it refuses takes nothing, and leaves
        // no window of its network behind.
        LookupWindow? wide = subject.WideKey(prefix) is { } wideKey
            ? Current(wideKey, RateLimitWideLayer.PermitsFor(allowance.PermitLimit), now, length)
            : null;
        if (wide is { IsFull: true })
        {
            return PasskeyLookupAdmission.Refused(clientAddress, wait, byWideLayer: true);
        }

        var own = Current(subject.Key(prefix), allowance.PermitLimit, now, length);
        if (!own.TryTake())
        {
            return PasskeyLookupAdmission.Refused(clientAddress, wait, byWideLayer: false);
        }

        if (wide is not null && !wide.TryTake())
        {
            // The /48 filled between the look and the take: the network's place goes back.
            own.Return();
            return PasskeyLookupAdmission.Refused(clientAddress, wait, byWideLayer: true);
        }

        return PasskeyLookupAdmission.Admitted(clientAddress, new LookupPlace(own, wide), wait);
    }

    /// <summary>
    /// The lookup that holds <paramref name="place"/> asked about an address of
    /// <paramref name="account"/>: a sign-in of that account from the same network, within the
    /// window, gives the place back.
    /// </summary>
    internal void Asked(RateLimitAddress clientAddress, LookupPlace place, SignInProof account)
    {
        var now = _clock.GetTimestamp();

        // A lookup named after its own window ended can give nothing back, so it is not recorded:
        // it would stand over a later lookup of the same account that can (a slow read names its
        // account after the window it took its place in).
        if (place.Own.EndsAt <= now)
        {
            return;
        }

        // The lookups before it wait on under it, from the first whose window is still open.
        _asked.AddOrUpdate(
            (clientAddress.Network, account.Key),
            _ => new AskedLookup(place, null),
            (_, latest) => new AskedLookup(place, FirstOpen(latest, now)));
    }

    /// <summary>
    /// A sign-in proved <paramref name="proved"/> from <paramref name="clientAddress"/>: one lookup
    /// of that account from that network, in a window still open, gets its place back, in the
    /// very windows it took it from.
    /// </summary>
    public void Answered(RateLimitAddress clientAddress, SignInProof proved)
    {
        var key = (clientAddress.Network, proved.Key);
        while (_asked.TryGetValue(key, out var latest))
        {
            var taken = latest.Earlier is { } earlier
                ? _asked.TryUpdate(key, earlier, latest)
                : _asked.TryRemove(KeyValuePair.Create(key, latest));
            if (!taken)
            {
                // Another request changed the waiting lookups: read them again.
                continue;
            }

            if (latest.Place.Own.EndsAt > _clock.GetTimestamp())
            {
                latest.Place.Own.Return();
                latest.Place.Wide?.Return();
                return;
            }

            // Its window has ended: it gives nothing back, and the sign-in goes on to the lookup
            // under it, whose window may still be open (after a change of the numbers).
        }
    }

    /// <summary>
    /// The first lookup, from <paramref name="latest"/> down, whose window is still open; null when
    /// none is. The ended ones above it are dropped: they can give nothing back.
    /// </summary>
    private static AskedLookup? FirstOpen(AskedLookup? latest, long now)
    {
        while (latest is not null && latest.Place.Own.EndsAt <= now)
        {
            latest = latest.Earlier;
        }

        return latest;
    }

    /// <summary>The window of <paramref name="key"/> that is open now, opening one when the last has ended.</summary>
    private LookupWindow Current(string key, int permitLimit, long now, long length) =>
        _windows.AddOrUpdate(
            key,
            _ => new LookupWindow(permitLimit, now + length),
            (_, window) => window.EndsAt > now ? window : new LookupWindow(permitLimit, now + length));

    /// <summary>Forgets every ended window and every lookup of one, at most once per window: the memory stays bounded.</summary>
    private void SweepEnded(long now, long length)
    {
        var next = Interlocked.Read(ref _nextSweep);
        if (now < next || Interlocked.CompareExchange(ref _nextSweep, now + length, next) != next)
        {
            return;
        }

        foreach (var window in _windows)
        {
            if (window.Value.EndsAt <= now)
            {
                _windows.TryRemove(window);
            }
        }

        foreach (var asked in _asked)
        {
            if (asked.Value.Place.Own.EndsAt <= now)
            {
                _asked.TryRemove(asked);
            }
        }
    }

    /// <summary>One layer's window: the places taken in it, up to its permits, until it ends.</summary>
    internal sealed class LookupWindow(int permitLimit, long endsAt)
    {
        private int _taken;

        /// <summary>When the window ends, and every place in it with it, on the clock's monotonic count.</summary>
        public long EndsAt { get; } = endsAt;

        /// <summary>Whether every place is taken.</summary>
        public bool IsFull => Volatile.Read(ref _taken) >= permitLimit;

        /// <summary>Takes one place: false, taking nothing, when the window is full.</summary>
        public bool TryTake()
        {
            while (true)
            {
                var taken = Volatile.Read(ref _taken);
                if (taken >= permitLimit)
                {
                    return false;
                }

                if (Interlocked.CompareExchange(ref _taken, taken + 1, taken) == taken)
                {
                    return true;
                }
            }
        }

        /// <summary>Gives one place back; nothing when none is taken.</summary>
        public void Return()
        {
            while (true)
            {
                var taken = Volatile.Read(ref _taken);
                if (taken <= 0 || Interlocked.CompareExchange(ref _taken, taken - 1, taken) == taken)
                {
                    return;
                }
            }
        }
    }

    /// <summary>One lookup's place: its network's window, and its /48's when it has one.</summary>
    internal sealed record LookupPlace(LookupWindow Own, LookupWindow? Wide);

    /// <summary>
    /// One lookup of a network about an account that waits for its sign-in: the windows it took its
    /// place from, and the lookup before it that still waits. Compared by reference, so a sign-in
    /// takes exactly the lookup it read.
    /// </summary>
    private sealed class AskedLookup(LookupPlace place, AskedLookup? earlier)
    {
        public LookupPlace Place { get; } = place;

        public AskedLookup? Earlier { get; } = earlier;
    }
}

/// <summary>
/// What the passkey lookup allowance decided for one lookup: a place, or a refusal with the wait
/// the client is told.
/// </summary>
public sealed class PasskeyLookupAdmission
{
    private const string ItemKey = "Auth_API.PasskeyLookupAdmission";

    private PasskeyLookupAdmission(RateLimitAddress clientAddress, PasskeyLookupAllowance.LookupPlace? place, TimeSpan retryAfter, bool onWideLayer)
    {
        ClientAddress = clientAddress;
        Place = place;
        RetryAfter = retryAfter;
        OnWideLayer = onWideLayer;
    }

    /// <summary>The network the lookup came from.</summary>
    public RateLimitAddress ClientAddress { get; }

    /// <summary>The lookup's place; null when it was refused.</summary>
    internal PasskeyLookupAllowance.LookupPlace? Place { get; }

    /// <summary>Whether the lookup has a place: false when the allowance refused it.</summary>
    public bool IsAdmitted => Place is not null;

    /// <summary>The wait a refusal tells the client: the window's length, as a window's own refusal tells it.</summary>
    public TimeSpan RetryAfter { get; }

    /// <summary>The /48 refused the lookup: a refusal then names that layer.</summary>
    public bool OnWideLayer { get; }

    internal static PasskeyLookupAdmission Admitted(RateLimitAddress clientAddress, PasskeyLookupAllowance.LookupPlace place, TimeSpan retryAfter) =>
        new(clientAddress, place, retryAfter, onWideLayer: false);

    internal static PasskeyLookupAdmission Refused(RateLimitAddress clientAddress, TimeSpan retryAfter, bool byWideLayer) =>
        new(clientAddress, null, retryAfter, byWideLayer);

    /// <summary>The admission marked on this request; null when the request is not a lookup the allowance counts.</summary>
    public static PasskeyLookupAdmission? Of(HttpContext context) =>
        context.Items.TryGetValue(ItemKey, out var marked) ? marked as PasskeyLookupAdmission : null;

    /// <summary>Marks this admission on the request, for the rate limiter that runs next.</summary>
    public void MarkOn(HttpContext context) => context.Items[ItemKey] = this;

    /// <summary>
    /// The <c>passkey-lookup</c> policy's partition for this lookup: no window for one the allowance
    /// let through, and the limiter's own refusal, with the window's wait and its layer, for one it
    /// refused.
    /// </summary>
    public RateLimitPartition<string> Partition(int settingsVersion) =>
        AllowancePartition.For("passkey-lookup", settingsVersion, IsAdmitted, RetryAfter, OnWideLayer);
}

/// <summary>
/// One passkey lookup, as the allowance sees it (OI-326 B2): the admission the middleware gave it,
/// and the account its handler says the address belongs to. Request-scoped.
/// </summary>
public sealed class PasskeyLookupContext(PasskeyLookupAllowance allowance) : IPasskeyLookupAllowance
{
    /// <summary>The rate-limit policy whose allowance this is.</summary>
    public const string PolicyName = "passkey-lookup";

    private PasskeyLookupAdmission? _admission;

    /// <summary>The admission the allowance gave this lookup, before the rate limiter.</summary>
    public void Hold(PasskeyLookupAdmission admission) => _admission = admission;

    /// <inheritdoc />
    public void AccountAsked(SignInProof account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (_admission is { Place: { } place } admission)
        {
            allowance.Asked(admission.ClientAddress, place, account);
        }
    }
}
