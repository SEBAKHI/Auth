namespace Auth.Domain.ValueObjects;

/// <summary>
/// What the statement that records a completed sign-in did: the lock transition it
/// made, and the last sign-in time it replaced, both read from its own
/// <c>OUTPUT</c> clause.
/// </summary>
/// <remarks>
/// A separate value rather than a wider <see cref="AccountLockTransition"/>: the four
/// other lock statements share that type and have no reason to read the last
/// sign-in. The previous time comes from <c>deleted.[LastLoginUtc]</c>, never from the
/// entity in memory, which every sign-in exit overwrites before the statement runs
/// (<c>User.RecordSuccessfulLogin</c>).
/// </remarks>
/// <param name="Transition">The lock columns before and after the statement.</param>
/// <param name="PriorLastLoginUtc">The account's last sign-in before this one; null when it had none.</param>
public sealed record RecordedSignIn(AccountLockTransition Transition, DateTime? PriorLastLoginUtc)
{
    /// <summary>The previous sign-in as a reading that cannot be mistaken for "unknown".</summary>
    public PriorSignIn Prior => PriorLastLoginUtc is { } at ? PriorSignIn.At(at) : PriorSignIn.Never;
}
