using System.Security.Claims;

namespace Auth.Application.Interfaces;

/// <summary>
/// Which revocation reaches an access token that otherwise validates (OI-293, extracted from
/// introspection): its own <c>jti</c>, its session (<c>sid</c>), or the person's sign-out of
/// everything since it was issued (<c>sub</c> and <c>iat</c>). One place, so introspection and the
/// token-exchange grant can never disagree on whether a token is still alive.
/// </summary>
public interface IAccessTokenRevocationCheck
{
    /// <summary>
    /// The first revocation that reaches the token whose claims are <paramref name="claims"/>, in
    /// the order token, session, person; <see cref="AccessTokenRevocation.None"/> when none does.
    /// A claim the token does not carry is a check that does not apply, never a refusal.
    /// </summary>
    /// <param name="claims">The validated token's claims, under their original names.</param>
    AccessTokenRevocation Check(ClaimsPrincipal claims);
}

/// <summary>What revoked an access token, if anything.</summary>
public enum AccessTokenRevocation
{
    /// <summary>No revocation reaches the token.</summary>
    None = 0,

    /// <summary>The token itself, by its <c>jti</c>.</summary>
    Token = 1,

    /// <summary>Its session, by its <c>sid</c>: a sign-out, a session ended from the list, a single logout.</summary>
    Session = 2,

    /// <summary>The person signed out of everything after the token was issued.</summary>
    User = 3,
}
