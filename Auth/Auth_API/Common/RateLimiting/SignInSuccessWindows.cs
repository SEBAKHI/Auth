using System.Threading.RateLimiting;
using Auth.Application.Interfaces;
using Auth.Shared.RateLimiting;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// The window of sign-in successes of each thing a right secret proves (OI-326 B1; deviation 470,
/// owner decision (b)): an account, an invitation, an emailed code's pending row, or a person at a
/// provider (<see cref="SignInProof"/>). It says how many successes naming that one thing may give
/// their place back to the sign-in allowance in a window, at the <c>login</c> policy's numbers. A
/// success past that keeps its place, as one failure of its network; the window itself refuses
/// nobody.
/// </summary>
/// <remarks>
/// <para>
/// Why: the allowance counts failures, so a right secret no longer spends anything. Without these
/// windows, one known secret (an account's password, an invitation's link, an emailed code still
/// pending, a provider's sign-in to an address that cannot register) could be sent again without
/// limit from one network, each time for free. With them, one network gives back at most this
/// many successes per secret in a window, then pays for the rest out of its failure allowance.
/// Nobody signing in honestly reaches it, and many people each with a secret of their own (an
/// office opening its invitations, signing up by emailed code) each have their own window.
/// </para>
/// <para>
/// Why it never refuses: a refusal on a full window would let anyone holding one factor of an
/// account (a leaked password) shut its owner out of every entry, the passkey included, for as long
/// as they kept going. A success past the window still goes on; only its place is not given back.
/// </para>
/// <para>
/// A success is taken with one atomic acquire when its handler marks it, never a probe first, so
/// concurrent successes of one secret cannot all pass a window that has room for some of them.
/// Keyed <c>v{settings version}:{kind}:{id}</c>, from ids only, in memory, per process (RL8), like
/// every other window here.
/// </para>
/// </remarks>
public sealed class SignInSuccessWindows : IDisposable
{
    private readonly PartitionedRateLimiter<string> _windows;
    private readonly Func<int> _settingsVersion;

    /// <param name="settingsVersion">The system settings version, stamped into every key.</param>
    /// <param name="allowance">The window per proof, the <c>login</c> policy's numbers, read when a window opens.</param>
    public SignInSuccessWindows(Func<int> settingsVersion, Func<FixedWindowBudget> allowance)
    {
        _settingsVersion = settingsVersion;
        _windows = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => allowance().Options()));
    }

    /// <summary>
    /// Takes one success from the window of what <paramref name="proved"/> names: true when it had
    /// room, false when the window was full and nothing was taken.
    /// </summary>
    public bool TryTake(SignInProof proved)
    {
        using var success = _windows.AttemptAcquire(KeyOf(proved));
        return success.IsAcquired;
    }

    /// <summary>The key of <paramref name="proved"/>'s window: the settings version, then the proof's kind and id.</summary>
    public string KeyOf(SignInProof proved) => $"v{_settingsVersion()}:{proved.Key}";

    public void Dispose() => _windows.Dispose();
}
