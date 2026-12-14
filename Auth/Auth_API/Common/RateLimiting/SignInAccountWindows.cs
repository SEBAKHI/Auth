using System.Threading.RateLimiting;
using Auth.Shared.RateLimiting;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// Each account's window of sign-in successes (OI-326 B1, a manager decision on capacity): a
/// success that gives its place back to the sign-in allowance counts on the account it proved, at
/// the <c>login</c> policy's numbers, and an attempt on an account whose window is full is refused
/// before its secret is checked.
/// </summary>
/// <remarks>
/// <para>
/// Why: the allowance counts failures, so a right password no longer spends anything. Without this
/// window, one account whose password is known could ask for password hashes without limit from
/// one network. Nobody signing in honestly reaches it.
/// </para>
/// <para>
/// It fills only with successes, which need the secret, so it never refuses an attempt on an
/// account that has had none in the window, and an account nobody holds is never refused by it.
/// Keyed <c>v{settings version}:sub:{account}</c>, in memory, per process (RL8), like every other
/// window here.
/// </para>
/// </remarks>
public sealed class SignInAccountWindows : IDisposable
{
    private readonly PartitionedRateLimiter<string> _windows;
    private readonly Func<int> _settingsVersion;
    private readonly Func<FixedWindowBudget> _allowance;

    /// <param name="settingsVersion">The system settings version, stamped into every key.</param>
    /// <param name="allowance">The window per account, the <c>login</c> policy's numbers, read when a window opens.</param>
    public SignInAccountWindows(Func<int> settingsVersion, Func<FixedWindowBudget> allowance)
    {
        _settingsVersion = settingsVersion;
        _allowance = allowance;
        _windows = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => allowance().Options()));
    }

    /// <summary>The wait a refusal tells the client: the window's length.</summary>
    public TimeSpan Window => TimeSpan.FromSeconds(_allowance().WindowSeconds);

    /// <summary>Whether <paramref name="accountId"/> may have another success in its window; spends nothing.</summary>
    public bool HasRoom(Guid accountId)
    {
        using var probe = _windows.AttemptAcquire(Key(accountId), 0);
        return probe.IsAcquired;
    }

    /// <summary>Counts one success on <paramref name="accountId"/>'s window.</summary>
    public void Spend(Guid accountId)
    {
        using var success = _windows.AttemptAcquire(Key(accountId));
    }

    private string Key(Guid accountId) => RateLimitSubject.Person(accountId.ToString()).Key($"v{_settingsVersion()}:");

    public void Dispose() => _windows.Dispose();
}
