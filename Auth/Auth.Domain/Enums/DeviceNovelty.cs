namespace Auth.Domain.Enums;

/// <summary>
/// Whether a sign-in came from a browser the account was seen on before, as the
/// device ledger (<see cref="Entities.UserKnownDevice"/>) answered for it.
/// </summary>
/// <remarks>
/// An identification, never a credential: the identifier behind it is chosen by the
/// client. It describes a sign-in; it grants nothing.
/// </remarks>
public enum DeviceNovelty
{
    /// <summary>The ledger could not be read or written for this sign-in.</summary>
    Unknown = 0,

    /// <summary>The browser sent its device identifier and the ledger already held that signature.</summary>
    Known = 1,

    /// <summary>
    /// Anything weaker: a signature the ledger did not hold, one adopted from its
    /// pre-identifier form, or one built without an identifier at all.
    /// </summary>
    New = 2,
}
