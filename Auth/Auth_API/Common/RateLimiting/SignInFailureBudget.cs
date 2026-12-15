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
/// <para>
/// One reading of the allowance per reservation: its numbers are in every key, beside the settings
/// version, and travel with the key to size the window. So a window is only ever compared with the
/// reading that sized it, and a reading that changes them opens fresh windows, as a saved change
/// does, whatever brought it (a reloaded file, the database settings switched off, the short gap
/// while they reload).
/// </para>
/// </remarks>
public sealed class SignInFailureBudget : IDisposable
{
    private readonly PartitionedRateLimiter<FailureWindow> _failures;
    private readonly ConcurrentDictionary<string, int> _inFlight = new();
    private readonly Func<int> _settingsVersion;
    private readonly Func<FixedWindowBudget> _allowance;

    /// <param name="settingsVersion">The system settings version, stamped into every key.</param>
    /// <param name="allowance">The allowance per network, the <c>login</c> policy's numbers, read when a window opens.</param>
    public SignInFailureBudget(Func<int> settingsVersion, Func<FixedWindowBudget> allowance)
    {
        _settingsVersion = settingsVersion;
        _allowance = allowance;

        // Each layer's window counts failures up to twice its allowance, the reading its key names:
        // the second allowance is the one a passed bot check opens.
        _failures = PartitionedRateLimiter.Create<FailureWindow, string>(window =>
            RateLimitPartition.GetFixedWindowLimiter(window.Key, _ => Twice(window.Allowance).Options()));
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
        var allowance = _allowance();
        var prefix = $"v{_settingsVersion()}:{allowance.PermitLimit}/{allowance.WindowSeconds}:";
        var wait = TimeSpan.FromSeconds(allowance.WindowSeconds);

        var own = new FailureWindow(subject.Key(prefix), allowance);
        var ownStanding = TryHold(own, passedCheckExtends);
        if (ownStanding == Standing.Full)
        {
            return SignInAdmission.Refused(clientAddress, wait, byWideLayer: false);
        }

        FailureWindow? wide = subject.WideKey(prefix) is { } wideKey ? new FailureWindow(wideKey, Wide(allowance)) : null;
        var wideStanding = wide is { } wideWindow ? TryHold(wideWindow, passedCheckExtends) : Standing.WithinAllowance;
        if (wideStanding == Standing.Full)
        {
            Release(own.Key);
            return SignInAdmission.Refused(clientAddress, wait, byWideLayer: true);
        }

        return SignInAdmission.Admitted(
            clientAddress,
            new Reservation(this, own, wide),
            requiresPassedCheck: ownStanding == Standing.OverAllowance || wideStanding == Standing.OverAllowance,
            overOnWideLayerAlone: ownStanding != Standing.OverAllowance && wideStanding == Standing.OverAllowance,
            wait);
    }

    /// <summary>
    /// One more attempt running in <paramref name="window"/>, and where that leaves its layer; nothing
    /// held when it is <see cref="Standing.Full"/>.
    /// </summary>
    private Standing TryHold(FailureWindow window, bool passedCheckExtends)
    {
        var running = _inFlight.AddOrUpdate(window.Key, 1, (_, count) => count + 1);
        var allowance = window.Allowance.PermitLimit;
        var ceiling = Twice(allowance);

        // The window was sized by the reading its key names, the one compared here.
        var failed = ceiling - (_failures.GetStatistics(window)?.CurrentAvailablePermits ?? ceiling);
        var taken = failed + running;
        if (taken <= allowance)
        {
            return Standing.WithinAllowance;
        }

        if (passedCheckExtends && taken <= ceiling)
        {
            return Standing.OverAllowance;
        }

        Release(window.Key);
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

    public void Dispose() => _failures.Dispose();

    private enum Standing
    {
        /// <summary>Failures and attempts running, this one included, within the allowance.</summary>
        WithinAllowance,

        /// <summary>Above the allowance, within twice it: a passed bot check may carry the attempt.</summary>
        OverAllowance,

        /// <summary>No room: refused, nothing held.</summary>
        Full,
    }

    /// <summary>One layer's window of failures: its key, which names the reading, and that reading.</summary>
    internal readonly record struct FailureWindow(string Key, FixedWindowBudget Allowance);

    /// <summary>One attempt's place in both layers, held until disposed.</summary>
    public sealed class Reservation : IDisposable
    {
        private readonly SignInFailureBudget _budget;
        private readonly FailureWindow _own;
        private readonly FailureWindow? _wide;
        private bool _released;

        internal Reservation(SignInFailureBudget budget, FailureWindow own, FailureWindow? wide)
        {
            _budget = budget;
            _own = own;
            _wide = wide;
        }

        /// <summary>The attempt ended without a marked success: one failure on the network, and on its /48.</summary>
        public void Failed()
        {
            using var failure = _budget._failures.AttemptAcquire(_own);
            if (_wide is { } wide)
            {
                using var wideFailure = _budget._failures.AttemptAcquire(wide);
            }
        }

        /// <summary>The attempt is no longer running: its place in both layers is released.</summary>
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

/// <summary>
/// What the sign-in allowance decided for one attempt: a place, with or without the condition of a
/// passed bot check, or a refusal with the wait the client is told.
/// </summary>
public sealed class SignInAdmission
{
    private const string ItemKey = "Auth_API.SignInAdmission";

    private SignInAdmission(
        RateLimitAddress clientAddress, SignInFailureBudget.Reservation? reservation, bool requiresPassedCheck, bool onWideLayer, TimeSpan retryAfter)
    {
        ClientAddress = clientAddress;
        Reservation = reservation;
        RequiresPassedCheck = requiresPassedCheck;
        OnWideLayer = onWideLayer;
        RetryAfter = retryAfter;
    }

    /// <summary>The network the attempt came from: a success from it answers its passkey lookups (OI-326 B2).</summary>
    public RateLimitAddress ClientAddress { get; }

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
        RateLimitAddress clientAddress,
        SignInFailureBudget.Reservation reservation,
        bool requiresPassedCheck,
        bool overOnWideLayerAlone,
        TimeSpan retryAfter) =>
        new(clientAddress, reservation, requiresPassedCheck, overOnWideLayerAlone, retryAfter);

    internal static SignInAdmission Refused(RateLimitAddress clientAddress, TimeSpan retryAfter, bool byWideLayer) =>
        new(clientAddress, null, requiresPassedCheck: false, byWideLayer, retryAfter);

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
        AllowancePartition.For("sign-in", settingsVersion, admitted: Reservation is not null, RetryAfter, OnWideLayer);
}
