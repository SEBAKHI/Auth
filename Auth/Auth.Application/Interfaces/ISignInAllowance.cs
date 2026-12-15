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
/// Every success names what its secret proved (<see cref="SignInProof"/>), and gives its place back
/// only while that one thing's window, at the sign-in allowance's numbers, has room; past that, it
/// keeps its place as one failure (deviation 470, owner decision (b)). So one known secret cannot
/// turn the place it gives back into unbounded work from one network, whichever secret it is: an
/// account's password, an invitation's link, an emailed code or a provider's sign-in. The window
/// refuses nobody: neither a stranger holding one factor nor anyone else can shut an account's
/// owner out of any entry with it. And each secret has its own window, so many people with secrets
/// of their own (an office opening its invitations) all give their places back.
/// </para>
/// <para>
/// Outside such a surface (a signed-in person proving themself again) the mark is harmless: there
/// is no place to give back, and nothing is taken from any window.
/// </para>
/// </remarks>
public interface ISignInAllowance
{
    /// <summary>
    /// The success marker: the secret this request checks was right, whatever the attempt does
    /// next (a second factor, a confirmation, the account's state). The request's place goes back
    /// when it ends, unless what the secret proved has had its window's worth of successes.
    /// </summary>
    /// <param name="proved">
    /// What the secret proved; never null. A request takes one success from that window, once, at
    /// its first mark.
    /// </param>
    void SecretAccepted(SignInProof proved);
}

/// <summary>
/// What a right secret proved, which names the window its success takes from (OI-326 B1, deviation
/// 470 (b)). Built only by its factories, one per kind, so a mark always names something; and only
/// from ids, so a window's key never holds a token, a code or an address.
/// </summary>
public sealed record SignInProof
{
    private SignInProof(string kind, string id) => Key = $"{kind}:{id}";

    /// <summary>
    /// The window's key, without the settings version: the kind, then the id. Two proofs share a
    /// window exactly when their keys are equal.
    /// </summary>
    public string Key { get; }

    /// <summary>The account the secret proved: its password, its second factor, its passkey, a link it sent.</summary>
    /// <param name="accountId">The account's id.</param>
    public static SignInProof Account(Guid accountId) => new("account", accountId.ToString("D"));

    /// <summary>The invitation an invitation's link named, where no account is proven yet: its preview.</summary>
    /// <param name="invitationId">The invitation's id, never its token.</param>
    public static SignInProof Invitation(Guid invitationId) => new("invitation", invitationId.ToString("D"));

    /// <summary>
    /// The row whose emailed code matched, where the code names no account: a pending row whose
    /// address has none (the sign-up step, a refusal of the address), or a deletion code whose
    /// account is gone.
    /// </summary>
    /// <param name="codeRowId">The row's id, never its code or its address.</param>
    public static SignInProof EmailCode(Guid codeRowId) => new("email-code", codeRowId.ToString("D"));

    /// <summary>
    /// The person a provider's verified token named, where it names no account here: the provider,
    /// and that person's subject id there.
    /// </summary>
    /// <param name="provider">
    /// The provider's own name (<see cref="IExternalAuthProvider.ProviderName"/>), never the name as
    /// a request spelled it: the providers are looked up whatever the case, so each spelling would
    /// be a window of its own.
    /// </param>
    /// <param name="subject">The person's subject id at the provider, never the token or the address.</param>
    public static SignInProof ProviderIdentity(string provider, string subject) =>
        new("provider", $"{provider.ToLowerInvariant()}:{subject}");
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
    /// The bot check asked its provider about this request's token, or may have: its verification
    /// made a call, or threw (deviation 471, owner decision (b)). In the second allowance, a request
    /// that does not succeed counts only when its token was asked about. A request whose caller
    /// leaves while the provider is answering counts too, so leaving mid-call costs as much as
    /// waiting for the answer. One that carried no token, or one the check judged without asking (a
    /// malformed token, the breaker open), or one refused before the check (a bad body, an empty
    /// password), gets its place back.
    /// </summary>
    void ProviderAsked();

    /// <summary>
    /// The error to return for such a request whose verdict was not <c>Passed</c>; the API answers
    /// it with its rate limiter's own refusal. A refusal of the allowance, not of the check: under
    /// Monitor the check itself still refuses nothing.
    /// </summary>
    Error Refuse();
}
