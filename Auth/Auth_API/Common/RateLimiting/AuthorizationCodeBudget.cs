using System.Threading.RateLimiting;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// The window of authorization codes each person's live session is issued (OI-326 PR E): every code, at the
/// authorization endpoint and at its resume, first takes one from its person's window, at R1's number
/// (<see cref="AuthorizationRequestCeiling"/>): 1,200 an hour with the defaults.
/// </summary>
/// <remarks>
/// <para>
/// Why: R1 counts the requests that wait for a sign-in, and a code is issued without one. Before this, the
/// <c>authorize</c> policy counted every request on its network; without it, and with the gateway's auth
/// bucket leaving these endpoints to the general one, one account's session could have written codes at the
/// general bucket's speed. Nobody signing in reaches the window (a few applications an hour); a script holding
/// one session does. Many accounts get many windows: the cost the owner accepted for counting people (Q1).
/// </para>
/// <para>
/// The windows are fixed and aligned on the clock, so a refused code is told exactly when its window ends. In
/// memory, per process (RL8), keyed <c>v{settings version}:{permits}/{seconds}:sub:{id}:{window}</c> from the
/// person's id alone: the reading that sized a window is the one its key names, and a saved change of either
/// number opens fresh windows.
/// </para>
/// </remarks>
public sealed class AuthorizationCodeBudget : IDisposable
{
    private readonly PartitionedRateLimiter<CodeWindow> _windows;
    private readonly Func<int> _settingsVersion;
    private readonly Func<FixedWindowBudget> _budget;
    private readonly TimeProvider _time;

    /// <param name="settingsVersion">The system settings version, stamped into every key.</param>
    /// <param name="budget">The window per person, R1's numbers, read once per code.</param>
    /// <param name="time">The clock the windows are aligned on.</param>
    public AuthorizationCodeBudget(Func<int> settingsVersion, Func<FixedWindowBudget> budget, TimeProvider time)
    {
        _settingsVersion = settingsVersion;
        _budget = budget;
        _time = time;
        _windows = PartitionedRateLimiter.Create<CodeWindow, string>(window =>
            RateLimitPartition.GetFixedWindowLimiter(window.Key, _ => window.Budget.Options()));
    }

    /// <summary>
    /// Takes one code from the window of <paramref name="userId"/>: true when it had room; false when it was
    /// full and nothing was taken, with the time left until the window ends.
    /// </summary>
    public bool TryTake(Guid userId, out TimeSpan retryAfter)
    {
        var budget = _budget();
        var length = TimeSpan.FromSeconds(Math.Max(1, budget.WindowSeconds)).Ticks;
        var now = _time.GetUtcNow().UtcTicks;
        var window = now / length;

        // A window's own limiter starts when its first code arrives, never before the window does, so it
        // never refills while its key is in use: the next window is a new key.
        using var code = _windows.AttemptAcquire(new CodeWindow(
            $"v{_settingsVersion()}:{budget.PermitLimit}/{budget.WindowSeconds}:sub:{userId:D}:{window}", budget));

        retryAfter = code.IsAcquired ? TimeSpan.Zero : TimeSpan.FromTicks((window + 1) * length - now);
        return code.IsAcquired;
    }

    public void Dispose() => _windows.Dispose();

    /// <summary>One person's window: its key, which names the reading, and that reading.</summary>
    private readonly record struct CodeWindow(string Key, FixedWindowBudget Budget);
}
