using System.Collections.Concurrent;
using System.Threading.RateLimiting;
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
/// </remarks>
public sealed class TokenAssertionFailureBudget : IDisposable
{
    private readonly PartitionedRateLimiter<string> _failures;
    private readonly PartitionedRateLimiter<string> _wideFailures;
    private readonly ConcurrentDictionary<string, int> _inFlight = new();
    private readonly Func<int> _settingsVersion;
    private readonly Func<FixedWindowBudget> _perAddress;

    /// <param name="settingsVersion">The system settings version, stamped into every key.</param>
    /// <param name="perAddress">The allowance per network, read when a window opens.</param>
    public TokenAssertionFailureBudget(Func<int> settingsVersion, Func<FixedWindowBudget> perAddress)
    {
        _settingsVersion = settingsVersion;
        _perAddress = perAddress;
        _failures = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => perAddress().Options()));
        _wideFailures = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => Wide(perAddress()).Options()));
    }

    /// <summary>
    /// A place for one verification from this network, or null when either layer has no room left:
    /// it has failed in this window, and its failures and the verifications still running fill its
    /// allowance.
    /// </summary>
    public Reservation? TryReserve(RateLimitAddress clientAddress)
    {
        var subject = RateLimitSubject.Address(clientAddress);
        var prefix = $"v{_settingsVersion()}:";
        var key = subject.Key(prefix);
        if (!TryHold(_failures, key, _perAddress().PermitLimit))
        {
            return null;
        }

        var wideKey = subject.WideKey(prefix);
        if (wideKey is not null && !TryHold(_wideFailures, wideKey, Wide(_perAddress()).PermitLimit))
        {
            Release(key);
            return null;
        }

        return new Reservation(this, key, wideKey);
    }

    /// <summary>
    /// One more verification in progress in the layer <paramref name="key"/> names; false, holding
    /// nothing, when that layer has failed in this window and its failures and the verifications
    /// still running fill it.
    /// </summary>
    private bool TryHold(PartitionedRateLimiter<string> failures, string key, int permitLimit)
    {
        var running = _inFlight.AddOrUpdate(key, 1, (_, count) => count + 1);
        var available = failures.GetStatistics(key)?.CurrentAvailablePermits ?? long.MaxValue;

        // The allowance is read again here; the key carries the settings version, so a saved
        // change opens a fresh partition sized by the same reading. The layer's own window decides
        // whether it has failed: never the other layer's.
        var failedThisWindow = available < permitLimit;
        if (!failedThisWindow || available - running >= 0)
        {
            return true;
        }

        Release(key);
        return false;
    }

    private void Release(string key)
    {
        if (_inFlight.AddOrUpdate(key, 0, (_, count) => count - 1) <= 0)
        {
            _inFlight.TryRemove(new KeyValuePair<string, int>(key, 0));
        }
    }

    /// <summary>The /48's allowance: the network's permits times the layer's factor, in its window.</summary>
    private static FixedWindowBudget Wide(FixedWindowBudget perAddress) =>
        new(RateLimitWideLayer.PermitsFor(perAddress.PermitLimit), perAddress.WindowSeconds);

    public void Dispose()
    {
        _failures.Dispose();
        _wideFailures.Dispose();
    }

    /// <summary>One verification's place in both layers' allowances, held until disposed.</summary>
    public sealed class Reservation : IDisposable
    {
        private readonly TokenAssertionFailureBudget _budget;
        private readonly string _key;
        private readonly string? _wideKey;
        private bool _released;

        internal Reservation(TokenAssertionFailureBudget budget, string key, string? wideKey)
        {
            _budget = budget;
            _key = key;
            _wideKey = wideKey;
        }

        /// <summary>
        /// The request did not reach an application's budget (its assertion did not verify, was a
        /// copy of one already counted, or its verification failed): one failure is counted on the
        /// network, and on its /48.
        /// </summary>
        public void Failed()
        {
            using var failure = _budget._failures.AttemptAcquire(_key);
            if (_wideKey is not null)
            {
                using var wideFailure = _budget._wideFailures.AttemptAcquire(_wideKey);
            }
        }

        public void Dispose()
        {
            if (!_released)
            {
                _released = true;
                _budget.Release(_key);
                if (_wideKey is not null)
                {
                    _budget.Release(_wideKey);
                }
            }
        }
    }
}
