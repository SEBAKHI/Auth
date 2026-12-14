using ErrorOr;

namespace Auth.Application.Interfaces;

/// <summary>
/// What the handler of an anonymous sign-in surface tells its network's sign-in allowance about
/// the attempt it handles (OI-326, owner decision Q2). Request-scoped; the API implements it.
/// </summary>
/// <remarks>
/// <para>
/// The allowance counts failed attempts, not attempts: an attempt on such a surface holds one
/// place in its network's allowance from the moment it arrives, and gives it back only when its
/// handler says, on its success path, that the secret it checks was right
/// (<see cref="SecretAccepted"/>). Nothing else gives it back. Never the response's status: many
/// refusals follow a right secret (an address not confirmed yet, a passkey-only administrator, an
/// account at its session limit), and many successes prove nothing (an answer that is the same
/// for every address).
/// </para>
/// <para>
/// An attempt that proves an account's secret also counts on that account's own window, at the
/// sign-in allowance's numbers (<see cref="AccountRefusal"/>), so one right password cannot turn
/// the place it gives back into unbounded password hashing from one network.
/// </para>
/// <para>
/// Outside such a surface (a signed-in person proving themself again) both are harmless: there is
/// no place to give back, and the account's window is still asked.
/// </para>
/// </remarks>
public interface ISignInAllowance
{
    /// <summary>
    /// The success marker: the secret this request checks was right, whatever the attempt does
    /// next (a second factor, a confirmation, the account's state). The request's place goes back
    /// when it ends; and when <see cref="AccountRefusal"/> named an account, the success counts on
    /// that account's window.
    /// </summary>
    void SecretAccepted();

    /// <summary>
    /// Asks, without spending anything, whether the account <paramref name="accountId"/> may have
    /// another sign-in in its window, and names it as the account this attempt counts on.
    /// </summary>
    /// <returns>
    /// Null when it may. Otherwise the error to return at once, before anything else is checked or
    /// written; the API answers the request with its rate limiter's own refusal. A window fills only
    /// with successes, which need the secret, so the answer tells nothing about an account to
    /// someone who does not hold it.
    /// </returns>
    Error? AccountRefusal(Guid accountId);
}

/// <summary>
/// Q3 (b) of OI-326: a request on a bot-checked sign-in surface that arrived when its network had
/// spent its failure allowance, but not twice over, goes on only when the bot check passed it.
/// Request-scoped; the API implements it.
/// </summary>
public interface ISignInAllowanceBotCheck
{
    /// <summary>Whether this request goes on only with a <c>Passed</c> verdict.</summary>
    bool RequiresPassedCheck { get; }

    /// <summary>
    /// The error to return for such a request whose verdict was not <c>Passed</c>; the API answers
    /// it with its rate limiter's own refusal. A refusal of the allowance, not of the check: under
    /// Monitor the check itself still refuses nothing.
    /// </summary>
    Error Refuse();
}
