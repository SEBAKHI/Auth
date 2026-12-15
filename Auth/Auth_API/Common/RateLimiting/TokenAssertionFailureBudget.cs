using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using Auth.Application.Configuration;
using Auth.Domain.Constants;
using Auth.Shared.RateLimiting;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// How many client assertions that did not reach an application's budget one network may send to
/// the token endpoint in a window (OI-178): assertions that did not verify, copies of one already
/// counted, and verifications that threw or were abandoned. Sized by the token endpoint's
/// per-address budget. Counted on the client's network (OI-326): an IPv4 address, or an IPv6 /64,
/// whose /48 has an allowance of its own at <see cref="RateLimitWideLayer.Factor"/> times this one.
/// </summary>
/// <remarks>
/// <para>
/// Verification happens before the rate limiter, so that a verified application can count on
/// its own budget, and it reads the database. Once a network has spent this allowance, its
/// further assertions are refused without being verified until the window ends. A server that
/// shares its egress network with someone sending bad assertions shares this allowance too:
/// the same exposure the per-address budget had before.
/// </para>
/// <para>
/// Verifications in progress are held back only once the network has had a failure in the
/// window. Until then nothing it sent has failed, and a server renewing many people at the same
/// instant is never capped by concurrency: its requests reach its application's budget. From the
/// first failure on, each running verification holds a place in the allowance until it ends, so
/// a burst cannot pass the check before its failures are counted. What a network sending junk
/// gets is therefore one wave per window: the requests that arrive while its first failure is
/// still being verified, bounded by the edge's ceiling for requests that carry an assertion.
/// </para>
/// <para>
/// The /48 is a second allowance with the same rule: its own window of failures, its own count of
/// verifications in progress, summed over every /64 in it, and its own first failure. Each layer
/// decides from its own window whether it has failed, so a neighbour's failures never switch on
/// the check of a /64 that has not failed. They do count in the /48, whose places every /64 in it
/// shares: once its failures and its verifications in progress fill fifty allowances, every /64 in
/// it is refused until the window ends, the cost of the second layer (Q5). A reservation holds a
/// place in both layers and gives both back, whatever the verification's outcome.
/// </para>
/// <para>
/// One reading of the allowance per reservation (OI-326 B2): its numbers are in every key, beside
/// the settings version, and travel with the key to size the window, as in
/// <see cref="SignInFailureBudget"/>. So a window is only ever compared with the reading that
/// sized it, and a reading that changes the numbers opens fresh windows, as a saved change does,
/// whatever brought it.
/// </para>
/// <para>
/// A verified server is not held by its /48 (OI-326 B2, D4 (b), the owner's decision on row 472):
/// a verified, first-seen assertion records its key with the /64 it came from for a token's life
/// (<see cref="Verified"/>, <see cref="ExcuseLifetime"/>). A later request from that /64 that claims that key, read before
/// verification exactly as the verifier reads it, skips the /48's gate and takes no place there;
/// the /64's gate stays, and its failures count on the /64 alone. There is no allowance per
/// application across networks: one captured, unspent assertion excuses only its holder's own /64,
/// and its copies fail there. The pair is kept per key, the application's identity before any
/// verification; another key, of another application or of the same one, is excused only once it
/// has verified from that /64 itself. The entries end with that lifetime, on the clock's
/// monotonic count, so the memory stays bounded.
/// </para>
/// </remarks>
public sealed class TokenAssertionFailureBudget : IDisposable
{
    private readonly PartitionedRateLimiter<FailureWindow> _failures;
    private readonly ConcurrentDictionary<string, int> _inFlight = new();
    private readonly Func<int> _settingsVersion;
    private readonly Func<FixedWindowBudget> _perAddress;
    private readonly ConcurrentDictionary<(string Network, string KeyId), long> _excusedUntil = new();
    private readonly Func<TimeSpan> _excuseLifetime;
    private readonly TimeProvider _clock;
    private long _nextSweep;

    /// <param name="settingsVersion">The system settings version, stamped into every key.</param>
    /// <param name="perAddress">The allowance per network, read once per reservation.</param>
    /// <param name="excuseLifetime">
    /// How long a key that verified from a /64 excuses it from its /48, read when an excuse is
    /// recorded: <see cref="ExcuseLifetime"/> of the live token settings; of their defaults when
    /// omitted.
    /// </param>
    /// <param name="clock">The clock whose monotonic count excuses end by; the system's when omitted.</param>
    public TokenAssertionFailureBudget(
        Func<int> settingsVersion,
        Func<FixedWindowBudget> perAddress,
        Func<TimeSpan>? excuseLifetime = null,
        TimeProvider? clock = null)
    {
        _settingsVersion = settingsVersion;
        _perAddress = perAddress;
        _excuseLifetime = excuseLifetime ?? (() => ExcuseLifetime(new JwtSettings()));
        _clock = clock ?? TimeProvider.System;

        // Each window is sized by the reading its key names.
        _failures = PartitionedRateLimiter.Create<FailureWindow, string>(window =>
            RateLimitPartition.GetFixedWindowLimiter(window.Key, _ => window.Allowance.Options()));
    }

    /// <summary>
    /// A place for one verification from this network, or null when a layer it counts on has no
    /// room left: it has failed in this window, and its failures and the verifications still
    /// running fill its allowance. A request that claims <paramref name="claimedKeyId"/>, a key that
    /// verified from this /64 within its excuse's lifetime, counts on its /64 alone (D4 (b)).
    /// </summary>
    /// <param name="clientAddress">The client's network.</param>
    /// <param name="claimedKeyId">The key the request's assertion claims, read as the verifier reads it; null for none.</param>
    public Reservation? TryReserve(RateLimitAddress clientAddress, string? claimedKeyId = null)
    {
        var subject = RateLimitSubject.Address(clientAddress);
        var allowance = _perAddress();
        var prefix = $"v{_settingsVersion()}:{allowance.PermitLimit}/{allowance.WindowSeconds}:";

        var own = new FailureWindow(subject.Key(prefix), allowance);
        if (!TryHold(own))
        {
            return null;
        }

        // Excused: no gate at the /48, no place there, and a failure counts on the /64 alone.
        if (IsExcused(clientAddress, claimedKeyId))
        {
            return new Reservation(this, own, null);
        }

        FailureWindow? wide = subject.WideKey(prefix) is { } wideKey ? new FailureWindow(wideKey, Wide(allowance)) : null;
        if (wide is { } wideWindow && !TryHold(wideWindow))
        {
            Release(own.Key);
            return null;
        }

        return new Reservation(this, own, wide);
    }

    /// <summary>
    /// One more verification in progress in <paramref name="window"/>; false, holding nothing, when
    /// that layer has failed in this window and its failures and the verifications still running
    /// fill it.
    /// </summary>
    private bool TryHold(FailureWindow window)
    {
        var running = _inFlight.AddOrUpdate(window.Key, 1, (_, count) => count + 1);
        var permitLimit = window.Allowance.PermitLimit;

        // The window was sized by the reading its key names, the one compared here. The layer's
        // own window decides whether it has failed: never the other layer's.
        var available = _failures.GetStatistics(window)?.CurrentAvailablePermits ?? permitLimit;
        var failedThisWindow = available < permitLimit;
        if (!failedThisWindow || available - running >= 0)
        {
            return true;
        }

        Release(window.Key);
        return false;
    }

    private void Release(string key)
    {
        if (_inFlight.AddOrUpdate(key, 0, (_, count) => count - 1) <= 0)
        {
            _inFlight.TryRemove(new KeyValuePair<string, int>(key, 0));
        }
    }

    /// <summary>
    /// A verified, first-seen assertion signed with <paramref name="keyId"/> came from
    /// <paramref name="clientAddress"/>: that key, its application's before any verification,
    /// excuses this /64 from its /48 for <see cref="ExcuseLifetime"/>. Only the classification
    /// calls this, once the assertion has reached its application's budget: never for a claim
    /// alone.
    /// </summary>
    public void Verified(RateLimitAddress clientAddress, string keyId)
    {
        var now = _clock.GetTimestamp();
        var lifetime = ToTimestampTicks(_excuseLifetime());
        _excusedUntil[(clientAddress.Network, keyId)] = now + lifetime;
        SweepEnded(now, lifetime);
    }

    /// <summary>Whether <paramref name="claimedKeyId"/> verified from this /64 within its excuse's lifetime.</summary>
    private bool IsExcused(RateLimitAddress clientAddress, string? claimedKeyId) =>
        claimedKeyId is not null
        && _excusedUntil.TryGetValue((clientAddress.Network, claimedKeyId), out var endsAt)
        && endsAt > _clock.GetTimestamp();

    /// <summary>Forgets every ended excuse, at most once per excuse lifetime: the memory stays bounded.</summary>
    private void SweepEnded(long now, long lifetime)
    {
        var next = Interlocked.Read(ref _nextSweep);
        if (now < next || Interlocked.CompareExchange(ref _nextSweep, now + lifetime, next) != next)
        {
            return;
        }

        foreach (var excuse in _excusedUntil)
        {
            if (excuse.Value <= now)
            {
                _excusedUntil.TryRemove(excuse);
            }
        }
    }

    /// <summary>
    /// How long a key's excuse lasts: as long as the longest-lived token an assertion obtains, so
    /// a server that keeps its token valid keeps its excuse. The access-token lifetime of
    /// <paramref name="tokens"/>, never less than a machine token's or an exchanged token's.
    /// </summary>
    public static TimeSpan ExcuseLifetime(JwtSettings tokens) =>
        new[] { tokens.AccessTokenLifetime, MachineClients.AccessTokenLifetime, TokenExchangeGrant.MaxTokenLifetime }.Max();

    private long ToTimestampTicks(TimeSpan span) =>
        (long)Math.Ceiling(span.TotalSeconds * _clock.TimestampFrequency);

    /// <summary>The /48's allowance: the network's permits times the layer's factor, in its window.</summary>
    private static FixedWindowBudget Wide(FixedWindowBudget perAddress) =>
        new(RateLimitWideLayer.PermitsFor(perAddress.PermitLimit), perAddress.WindowSeconds);

    public void Dispose() => _failures.Dispose();

    /// <summary>One layer's window of failures: its key, which names the reading, and that reading.</summary>
    internal readonly record struct FailureWindow(string Key, FixedWindowBudget Allowance);

    /// <summary>One verification's place in both layers' allowances, held until disposed.</summary>
    public sealed class Reservation : IDisposable
    {
        private readonly TokenAssertionFailureBudget _budget;
        private readonly FailureWindow _own;
        private readonly FailureWindow? _wide;
        private bool _released;

        internal Reservation(TokenAssertionFailureBudget budget, FailureWindow own, FailureWindow? wide)
        {
            _budget = budget;
            _own = own;
            _wide = wide;
        }

        /// <summary>
        /// The request did not reach an application's budget (its assertion did not verify, was a
        /// copy of one already counted, or its verification failed): one failure is counted on the
        /// network, and on its /48.
        /// </summary>
        public void Failed()
        {
            using var failure = _budget._failures.AttemptAcquire(_own);
            if (_wide is { } wide)
            {
                using var wideFailure = _budget._failures.AttemptAcquire(wide);
            }
        }

        public void Dispose()
        {
            if (!_released)
            {
                _released = true;
                _budget.Release(_own.Key);
                if (_wide is { } wide)
                {
                    _budget.Release(wide.Key);
                }
            }
        }
    }
}
