using System.Threading.RateLimiting;
using Auth.Shared.Http;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// The windows of authorization codes each person's live sessions are issued (OI-326 PR E): every code, at the
/// authorization endpoint and at its resume, first takes one from its person's window in the class the browser
/// request barrier counts its request in, at the login policy's numbers: 20 a minute with the defaults.
/// </summary>
/// <remarks>
/// <para>
/// Why: R1 counts the requests that wait for a sign-in, and a code is issued without one. Before this, the
/// <c>authorize</c> policy counted every request on its network; without it, and with the gateway's auth
/// bucket leaving these endpoints to the general one, one account's session could have written codes at the
/// general bucket's speed. Nobody signing in reaches the window (a few applications a minute); a script holding
/// one session does. Many accounts get many windows: the cost the owner accepted for counting people (Q1).
/// </para>
/// <para>
/// Per class and at the login numbers (owner, row 487): a request the barrier counts apart, such as a
/// navigation from another site, spends its class's window alone, so a page on another site that keeps sending
/// a person's browser here spends that class and the person's own sign-ins still get their codes; and a refused
/// class is whole again one login window after the page stops. One account reaches the login permits per window
/// in each class, 20 a minute with the defaults: in two classes from a browser (none, and a navigation from
/// another site; another site's frame carries no sign-on cookie), and in three from a script that picks its
/// headers.
/// </para>
/// <para>
/// The windows are fixed and aligned on the clock, so a refused code is told exactly when its window ends. In
/// memory, per process (RL8), keyed <c>v{settings version}:[class:]{permits}/{seconds}:sub:{id}:{window}</c>
/// from the class and the person's id: the reading that sized a window is the one its key names, and a saved
/// change of either number opens fresh windows.
/// </para>
/// </remarks>
public sealed class AuthorizationCodeBudget : IDisposable
{
    private readonly PartitionedRateLimiter<CodeWindow> _windows;
    private readonly Func<int> _settingsVersion;
    private readonly Func<FixedWindowBudget> _budget;
    private readonly TimeProvider _time;

    /// <param name="settingsVersion">The system settings version, stamped into every key.</param>
    /// <param name="budget">
    /// The window per person and class: the login policy's permits and window (<c>RateLimiting:LoginPermitLimit</c>
    /// per <c>RateLimiting:LoginWindowSeconds</c>), read once per code.
    /// </param>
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
    /// Takes one code from the window of <paramref name="userId"/> in <paramref name="partition"/>: true when it
    /// had room; false when it was full and nothing was taken, with the time left until the window ends.
    /// </summary>
    /// <param name="partition">
    /// The barrier's class of the request the code is issued to, as <see cref="BrowserRequestBarrier.PartitionPrefix(string, HttpContext)"/>
    /// writes it after an empty prefix: empty, or the class and a colon.
    /// </param>
    /// <param name="userId">The person the code is issued to.</param>
    /// <param name="retryAfter">When refused, the time left until the window ends; otherwise zero.</param>
    public bool TryTake(string partition, Guid userId, out TimeSpan retryAfter)
    {
        var budget = _budget();
        var length = TimeSpan.FromSeconds(Math.Max(1, budget.WindowSeconds)).Ticks;
        var now = _time.GetUtcNow().UtcTicks;
        var window = now / length;

        // A window's own limiter starts when its first code arrives, never before the window does, so it
        // never refills while its key is in use: the next window is a new key.
        using var code = _windows.AttemptAcquire(new CodeWindow(
            $"v{_settingsVersion()}:{partition}{budget.PermitLimit}/{budget.WindowSeconds}:sub:{userId:D}:{window}", budget));

        retryAfter = code.IsAcquired ? TimeSpan.Zero : TimeSpan.FromTicks((window + 1) * length - now);
        return code.IsAcquired;
    }

    public void Dispose() => _windows.Dispose();

    /// <summary>One person's window in one class: its key, which names the reading, and that reading.</summary>
    private readonly record struct CodeWindow(string Key, FixedWindowBudget Budget);
}
