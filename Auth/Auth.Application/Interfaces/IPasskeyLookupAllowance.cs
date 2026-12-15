namespace Auth.Application.Interfaces;

/// <summary>
/// What the sign-in page's passkey lookup tells its network's allowance of lookups (OI-326 B2): the
/// account the address it asked about belongs to. Request-scoped; the API implements it.
/// </summary>
/// <remarks>
/// <para>
/// A lookup holds a place in its network's allowance from the moment it arrives. It gets that
/// place back when the account it asked about signs in from the same network within the window,
/// by any method: the sign-in's own success mark (<see cref="ISignInAllowance.SecretAccepted"/>)
/// gives it back. So the people of one office who look their address up and then sign in never
/// spend the allowance, and a stranger asking about many addresses spends it at once.
/// </para>
/// <para>
/// A lookup for an address with no account names nothing here and never gets its place back.
/// The account is held as its sign-in proof (<see cref="SignInProof.Account"/>), with the network,
/// never with the address that was asked about.
/// </para>
/// </remarks>
public interface IPasskeyLookupAllowance
{
    /// <summary>
    /// The address this lookup asked about belongs to <paramref name="account"/>: a sign-in of that
    /// account from the same network, within the window, gives the lookup's place back.
    /// </summary>
    /// <param name="account">The account, as its sign-in proof names it.</param>
    void AccountAsked(SignInProof account);
}
