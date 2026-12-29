using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using RefreshTokenEntity = Auth.Domain.Entities.RefreshToken;

namespace Auth.Application.Features.Authentication.RefreshToken;

/// <summary>
/// A renewal the browser has named (S14). It sends the same id until it has stored an answer, so a
/// renewal asked again because its answer never arrived is known as the same one, and gets the same token.
/// </summary>
/// <remarks>
/// Nothing is stored for it. The new token is derived from the presented one and the id under the keyring,
/// and is worked out again from the two: neither the id alone, nor what the database holds, gives it.
/// </remarks>
internal sealed class NamedRenewal
{
    // Until the first rotation of the platform key every purpose computes with the same one: the label is
    // what keeps this value apart from every other caller's.
    private const string Label = "refresh-token-successor:v1:";
    private const char Separator = '|';

    private readonly ICredentialHasher _credentialHasher;
    private readonly string _name;

    private NamedRenewal(ICredentialHasher credentialHasher, string presentedToken, Guid id)
    {
        _credentialHasher = credentialHasher;
        _name = $"{Label}{presentedToken}{Separator}{id:N}";
    }

    /// <summary>
    /// The renewal <paramref name="request"/> names, or null when it names none, or when the token belongs to
    /// an application: only the platform's own session is ever delivered as the cookie.
    /// </summary>
    public static NamedRenewal? Of(
        RefreshTokenCommand request, RefreshTokenEntity presented, ICredentialHasher credentialHasher) =>
        request.RenewalId is { } id && presented.ApplicationId is null
            ? new NamedRenewal(credentialHasher, request.RefreshToken, id)
            : null;

    /// <summary>The token this renewal is answered with, in the form of every refresh token.</summary>
    public string NewToken() => AsToken(_credentialHasher.Hash(CredentialPurpose.RefreshTokenSuccessor, _name));

    /// <summary>
    /// The token this same renewal was answered with when it spent <paramref name="spent"/>, under any key the
    /// keyring still accepts; null when another renewal spent it.
    /// </summary>
    public string? TokenGivenFor(RefreshTokenEntity spent) =>
        _credentialHasher.Candidates(CredentialPurpose.RefreshTokenSuccessor, _name)
            .ValuesFor(CredentialPurpose.RefreshTokenSuccessor)
            .Select(AsToken)
            .FirstOrDefault(token =>
                _credentialHasher.Verify(CredentialPurpose.RefreshToken, token, spent.ReplacedByTokenHash));

    private static string AsToken(string derived) => Convert.ToHexStringLower(Convert.FromBase64String(derived));
}
