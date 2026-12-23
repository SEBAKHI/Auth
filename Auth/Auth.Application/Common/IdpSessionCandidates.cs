using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;

namespace Auth.Application.Common;

/// <summary>
/// The browser session (single sign-on) an act leaves when it ends the person's others: the one whose cookie the
/// request carried.
/// </summary>
public static class IdpSessionCandidates
{
    /// <param name="credentialHasher">The hasher the cookie's value is stored by.</param>
    /// <param name="idpSessionToken">The plain cookie value.</param>
    /// <returns>The fingerprints it may be stored under; null when the request carried none, which leaves none.</returns>
    public static CredentialHashCandidates? ToSpare(ICredentialHasher credentialHasher, string? idpSessionToken)
    {
        ArgumentNullException.ThrowIfNull(credentialHasher);

        return string.IsNullOrEmpty(idpSessionToken)
            ? null
            : credentialHasher.Candidates(CredentialPurpose.IdpSession, idpSessionToken);
    }
}
