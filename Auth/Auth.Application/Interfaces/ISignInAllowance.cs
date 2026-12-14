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
/// A success that names the account its secret proved gives its place back only while that
/// account's own window, at the sign-in allowance's numbers, has room; past that, it keeps its
/// place as one failure. So one right password cannot turn the place it gives back into unbounded
/// password hashing from one network. The window refuses nobody: neither a stranger holding one
/// factor nor anyone else can shut an account's owner out of any entry with it.
/// </para>
/// <para>
/// Outside such a surface (a signed-in person proving themself again) the mark is harmless: there
/// is no place to give back, and nothing is taken from the account's window.
/// </para>
/// </remarks>
public interface ISignInAllowance
{
    /// <summary>
    /// The success marker: the secret this request checks was right, whatever the attempt does
    /// next (a second factor, a confirmation, the account's state). The request's place goes back
    /// when it ends, unless the account it names has had its window's worth of successes.
    /// </summary>
    /// <param name="provedAccount">
    /// The account the secret proved, where the endpoint knows one; null where it knows none. A
    /// request takes one success from that account's window, once, at its first mark that names it.
    /// </param>
    void SecretAccepted(Guid? provedAccount);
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
