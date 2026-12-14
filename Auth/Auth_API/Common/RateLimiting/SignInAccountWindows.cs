using System.Threading.RateLimiting;
using Auth.Shared.RateLimiting;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// Each account's window of sign-in successes (OI-326 B1, a manager decision on capacity): how many
/// successes naming the account may give their place back to the sign-in allowance in a window, at
/// the <c>login</c> policy's numbers. A success past that keeps its place, as one failure of its
/// network; the window itself refuses nobody.
/// </summary>
/// <remarks>
/// <para>
/// Why: the allowance counts failures, so a right password no longer spends anything. Without this
/// window, one account whose password is known could ask for password hashes without limit from
/// one network. With it, one network gives back at most this many successes per account in a
/// window, then pays for the rest out of its failure allowance. Nobody signing in honestly reaches it.
/// </para>
/// <para>
/// Why it never refuses: a refusal on a full window would let anyone holding one factor of an
/// account (a leaked password) shut its owner out of every entry, the passkey included, for as long
/// as they kept going. A success past the window still goes on; only its place is not given back.
/// </para>
/// <para>
/// A success is taken with one atomic acquire when its handler marks it, never a probe first, so
/// concurrent successes of one account cannot all pass a window that has room for some of them.
/// Keyed <c>v{settings version}:sub:{account}</c>, in memory, per process (RL8), like every other
/// window here.
/// </para>
/// </remarks>
public sealed class SignInAccountWindows : IDisposable
{
    private readonly PartitionedRateLimiter<string> _windows;
    private readonly Func<int> _settingsVersion;

    /// <param name="settingsVersion">The system settings version, stamped into every key.</param>
    /// <param name="allowance">The window per account, the <c>login</c> policy's numbers, read when a window opens.</param>
    public SignInAccountWindows(Func<int> settingsVersion, Func<FixedWindowBudget> allowance)
    {
        _settingsVersion = settingsVersion;
        _windows = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => allowance().Options()));
    }

    /// <summary>
    /// Takes one success from <paramref name="accountId"/>'s window: true when it had room, false
    /// when the window was full and nothing was taken.
    /// </summary>
    public bool TryTake(Guid accountId)
    {
        using var success = _windows.AttemptAcquire(Key(accountId));
        return success.IsAcquired;
    }

    private string Key(Guid accountId) => RateLimitSubject.Person(accountId.ToString()).Key($"v{_settingsVersion()}:");

    public void Dispose() => _windows.Dispose();
}
