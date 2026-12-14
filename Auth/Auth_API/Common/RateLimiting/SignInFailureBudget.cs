using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using Auth.Shared.RateLimiting;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// The sign-in failure allowance (OI-326, owner decisions Q2 and Q3 (b)): how many attempts on the
/// anonymous sign-in surfaces of the <c>login</c> policy one network may have failed, or have
/// running, in a window. Sized by that policy's own numbers. Counted on the client's network: an
/// IPv4 address, or an IPv6 /64, whose /48 has an allowance of its own at
/// <see cref="RateLimitWideLayer.Factor"/> times this one.
/// </summary>
/// <remarks>
/// <para>
/// An attempt holds a place from the moment it arrives, before the rate limiter, the database and
/// any password hash. It gives the place back when its handler marks a success; otherwise the
/// place becomes one failure in the window. So in each layer the failures of the window and the
/// attempts still running never exceed the allowance: a network guesses at the same speed as
/// before, the people behind one address who sign in successfully no longer use it up, and a
/// burst cannot pass the check before its failures are counted.
/// </para>
/// <para>
/// One difference from <see cref="TokenAssertionFailureBudget"/>, on purpose: the attempts running
/// are always counted, not only once the network has failed in the window. Each may cost a
/// password hash, and before this allowance one network never had more than its permit limit of
/// attempts running.
/// </para>
/// <para>
/// Above the allowance, and up to twice it, an attempt on a surface whose bot check is running may
/// still go on, but only when the check passes it: such an admission says so
/// (<see cref="SignInAdmission.RequiresPassedCheck"/>). Beyond twice the allowance, or above it
/// where no check runs, every attempt is refused until the window ends. Each layer decides from
/// its own window; a reservation holds a place in both layers and settles both.
/// </para>
/// </remarks>
public sealed class SignInFailureBudget : IDisposable
{
    private readonly PartitionedRateLimiter<string> _failures;
    private readonly PartitionedRateLimiter<string> _wideFailures;
    private readonly ConcurrentDictionary<string, int> _inFlight = new();
    private readonly Func<int> _settingsVersion;
    private readonly Func<FixedWindowBudget> _allowance;

    /// <param name="settingsVersion">The system settings version, stamped into every key.</param>
    /// <param name="allowance">The allowance per network, the <c>login</c> policy's numbers, read when a window opens.</param>
    public SignInFailureBudget(Func<int> settingsVersion, Func<FixedWindowBudget> allowance)
    {
        _settingsVersion = settingsVersion;
        _allowance = allowance;

        // Each layer's window counts failures up to twice its allowance: the second allowance is the
        // one a passed bot check opens.
        _failures = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => Twice(allowance()).Options()));
        _wideFailures = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => Twice(Wide(allowance())).Options()));
    }

    /// <summary>
    /// A place for one attempt from <paramref name="clientAddress"/>, or a refusal when a layer has
    /// no room left.
    /// </summary>
    /// <param name="clientAddress">The client's network.</param>
    /// <param name="passedCheckExtends">
    /// Whether a passed bot check may carry this attempt above the allowance: its surface is
    /// bot-checked and the check is running.
    /// </param>
    public SignInAdmission TryReserve(RateLimitAddress clientAddress, bool passedCheckExtends)
    {
        var subject = RateLimitSubject.Address(clientAddress);
        var prefix = $"v{_settingsVersion()}:";
        var allowance = _allowance();
        var wait = TimeSpan.FromSeconds(allowance.WindowSeconds);

        var key = subject.Key(prefix);
        var own = TryHold(_failures, key, allowance.PermitLimit, passedCheckExtends);
        if (own == Standing.Full)
        {
            return SignInAdmission.Refused(wait, byWideLayer: false);
        }

        var wideKey = subject.WideKey(prefix);
        var wide = wideKey is null
            ? Standing.WithinAllowance
            : TryHold(_wideFailures, wideKey, Wide(allowance).PermitLimit, passedCheckExtends);
        if (wide == Standing.Full)
        {
            Release(key);
            return SignInAdmission.Refused(wait, byWideLayer: true);
        }

        return SignInAdmission.Admitted(
            new Reservation(this, key, wideKey),
            requiresPassedCheck: own == Standing.OverAllowance || wide == Standing.OverAllowance,
            overOnWideLayerAlone: own != Standing.OverAllowance && wide == Standing.OverAllowance,
            wait);
    }

    /// <summary>
    /// One more attempt running in the layer <paramref name="key"/> names, and where that leaves the
    /// layer; nothing held when it is <see cref="Standing.Full"/>.
    /// </summary>
    private Standing TryHold(PartitionedRateLimiter<string> failures, string key, int allowance, bool passedCheckExtends)
    {
        var running = _inFlight.AddOrUpdate(key, 1, (_, count) => count + 1);
        var ceiling = Twice(allowance);

        // The allowance is read again here; the key carries the settings version, so a saved change
        // opens a fresh partition sized by the same reading.
        var failed = ceiling - (failures.GetStatistics(key)?.CurrentAvailablePermits ?? ceiling);
        var taken = failed + running;
        if (taken <= allowance)
        {
            return Standing.WithinAllowance;
        }

        if (passedCheckExtends && taken <= ceiling)
        {
            return Standing.OverAllowance;
        }

        Release(key);
        return Standing.Full;
    }

    private void Release(string key)
    {
        if (_inFlight.AddOrUpdate(key, 0, (_, count) => count - 1) <= 0)
        {
            _inFlight.TryRemove(new KeyValuePair<string, int>(key, 0));
        }
    }

    /// <summary>The /48's allowance: the network's permits times the layer's factor, in its window.</summary>
    private static FixedWindowBudget Wide(FixedWindowBudget perNetwork) =>
        new(RateLimitWideLayer.PermitsFor(perNetwork.PermitLimit), perNetwork.WindowSeconds);

    private static FixedWindowBudget Twice(FixedWindowBudget allowance) => new(Twice(allowance.PermitLimit), allowance.WindowSeconds);

    private static int Twice(int permits) => (int)Math.Min(2L * permits, int.MaxValue);

    public void Dispose()
    {
        _failures.Dispose();
        _wideFailures.Dispose();
    }

    private enum Standing
    {
        /// <summary>Failures and attempts running, this one included, within the allowance.</summary>
        WithinAllowance,

        /// <summary>Above the allowance, within twice it: a passed bot check may carry the attempt.</summary>
        OverAllowance,

        /// <summary>No room: refused, nothing held.</summary>
        Full,
    }

    /// <summary>One attempt's place in both layers, held until disposed.</summary>
    public sealed class Reservation : IDisposable
    {
        private readonly SignInFailureBudget _budget;
        private readonly string _key;
        private readonly string? _wideKey;
        private bool _released;

        internal Reservation(SignInFailureBudget budget, string key, string? wideKey)
        {
            _budget = budget;
            _key = key;
            _wideKey = wideKey;
        }

        /// <summary>The attempt ended without a marked success: one failure on the network, and on its /48.</summary>
        public void Failed()
        {
            using var failure = _budget._failures.AttemptAcquire(_key);
            if (_wideKey is not null)
            {
                using var wideFailure = _budget._wideFailures.AttemptAcquire(_wideKey);
            }
        }

        /// <summary>The attempt is no longer running: its place in both layers is released.</summary>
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

/// <summary>
/// What the sign-in allowance decided for one attempt: a place, with or without the condition of a
/// passed bot check, or a refusal with the wait the client is told.
/// </summary>
public sealed class SignInAdmission
{
    private const string ItemKey = "Auth_API.SignInAdmission";

    private SignInAdmission(SignInFailureBudget.Reservation? reservation, bool requiresPassedCheck, bool onWideLayer, TimeSpan retryAfter)
    {
        Reservation = reservation;
        RequiresPassedCheck = requiresPassedCheck;
        OnWideLayer = onWideLayer;
        RetryAfter = retryAfter;
    }

    /// <summary>The attempt's place; null when it was refused.</summary>
    public SignInFailureBudget.Reservation? Reservation { get; }

    /// <summary>Admitted above the allowance: it goes on only when the bot check passes it.</summary>
    public bool RequiresPassedCheck { get; }

    /// <summary>
    /// The /48 decided: it refused the attempt, or only the /48 is above its allowance. A refusal
    /// then names that layer, as a refusal by any /48 bucket does.
    /// </summary>
    public bool OnWideLayer { get; }

    /// <summary>The wait a refusal tells the client: the window's length, as a window's own refusal tells it.</summary>
    public TimeSpan RetryAfter { get; }

    internal static SignInAdmission Admitted(
        SignInFailureBudget.Reservation reservation, bool requiresPassedCheck, bool overOnWideLayerAlone, TimeSpan retryAfter) =>
        new(reservation, requiresPassedCheck, overOnWideLayerAlone, retryAfter);

    internal static SignInAdmission Refused(TimeSpan retryAfter, bool byWideLayer) =>
        new(null, requiresPassedCheck: false, byWideLayer, retryAfter);

    /// <summary>The admission marked on this request; null when the request is not a sign-in attempt the allowance counts.</summary>
    public static SignInAdmission? Of(HttpContext context) =>
        context.Items.TryGetValue(ItemKey, out var marked) ? marked as SignInAdmission : null;

    /// <summary>Marks this admission on the request, for the rate limiter that runs next.</summary>
    public void MarkOn(HttpContext context) => context.Items[ItemKey] = this;

    /// <summary>
    /// The <c>login</c> policy's partition for this attempt: no window for one the allowance let
    /// through (it counts failures, not attempts), and an immediate refusal, with the allowance's
    /// wait and its layer, for one it refused. Keys carry the settings version, like every other
    /// policy's; "|", never ":", so no address can spell them.
    /// </summary>
    public RateLimitPartition<string> Partition(int settingsVersion) =>
        Reservation is null
            ? RateLimitPartition.Get(
                $"v{settingsVersion}|sign-in|refused|{(OnWideLayer ? "ip48" : "ip")}|{RetryAfter.Ticks}",
                _ => new RefusingLimiter(RetryAfter, OnWideLayer))
            : RateLimitPartition.GetNoLimiter($"v{settingsVersion}|sign-in|admitted");
}
