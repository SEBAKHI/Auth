using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using ErrorOr;

namespace Auth.Domain.ValueObjects;

/// <summary>
/// What a sign-in took for true when its proof was accepted, asked again under the owner's lock at the
/// moment something is written for it: its session, or the second step it still has to pass (OI-114).
/// </summary>
/// <remarks>
/// <para>
/// A password is known to be the same one by the time it was last changed, never by its hash: hashing the
/// same password again at new parameters changes the hash alone, and must not refuse the person who typed it.
/// </para>
/// <para>
/// The time is the database's own, read with the hash the password was verified against. It is compared
/// here, in code, and never sent back as a parameter, which would be rounded on the way.
/// </para>
/// </remarks>
public sealed record class SignInPremise
{
    private readonly bool _passwordProven;
    private readonly DateTime? _passwordChangedAt;

    private SignInPremise(bool passwordProven, DateTime? passwordChangedAt)
    {
        _passwordProven = passwordProven;
        _passwordChangedAt = passwordChangedAt;
    }

    /// <summary>The premise of a sign-in.</summary>
    /// <param name="passwordProven">
    /// Whether it proved the account's password, in this request or in the first step of the same sign-in. A
    /// provider, an emailed code or a passkey proves nothing about the password, so a change of it refuses
    /// none of them.
    /// </param>
    /// <param name="passwordChangedAt">
    /// When the password had last been changed, as the account was read with the proof; null when it never was.
    /// </param>
    public static SignInPremise Of(bool passwordProven, DateTime? passwordChangedAt) =>
        new(passwordProven, passwordChangedAt);

    /// <summary>Whether the sign-in still stands on the account as it is now.</summary>
    /// <param name="account">The account's status and lock columns now; null when it is gone.</param>
    /// <param name="passwordChangedAt">When its password was last changed, now.</param>
    /// <param name="nowUtc">The instant to judge a lock's expiry against.</param>
    /// <returns>
    /// Success; or the answer of the sign-in page: the credentials are invalid (the password was replaced or
    /// removed since, or the account is gone), the status refuses, or an administrator locked the account. A
    /// lock raised by wrong passwords is not asked here: each door judged it by its own rules.
    /// </returns>
    public ErrorOr<Success> Judge(AccountLockState? account, DateTime? passwordChangedAt, DateTime nowUtc)
    {
        if (account is not { } now || (_passwordProven && passwordChangedAt != _passwordChangedAt))
        {
            return UserErrors.InvalidCredentials;
        }

        if (AccountLockState.StatusRefusal(now.Status) is { } statusRefusal)
        {
            return statusRefusal;
        }

        return now.Kind(nowUtc) == AccountLockKind.Admin
            ? now.LockRefusal(AccountLockKind.Admin)
            : Result.Success;
    }

    /// <summary>
    /// The reason the refused attempt is recorded with in the account's sign-in history: the ones the
    /// sign-in page writes for the same answers.
    /// </summary>
    /// <param name="refusal">The refusal <see cref="Judge"/> returned.</param>
    public string FailureReason(Error refusal)
    {
        if (refusal.Code == UserErrors.InvalidCredentials.Code)
        {
            return _passwordProven ? LoginFailureReasons.InvalidPassword : refusal.Description;
        }

        return refusal.Code == UserErrors.AccountInactive.Code || refusal.Code == UserErrors.AccountPending.Code
            ? refusal.Description
            : LoginFailureReasons.AccountLocked;
    }
}
