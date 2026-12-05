using System.Text.Json.Serialization;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.TokenExchange;

/// <summary>
/// OAuth 2.0 token request for the authorization_code grant (RFC 6749 §4.1.3)
/// with mandatory PKCE verification (RFC 7636).
/// </summary>
/// <param name="Code">The one-time authorization code.</param>
/// <param name="RedirectUri">Must equal the redirect_uri the code was issued for.</param>
/// <param name="ClientId">
/// The application code acting as the client id. Required from a public client; optional when the
/// request carries a client assertion, and then it must name the key's application (OI-171).
/// </param>
/// <param name="CodeVerifier">The PKCE code verifier.</param>
/// <param name="IpAddress">The client's IP address.</param>
/// <param name="UserAgent">The client's user agent.</param>
/// <param name="DeviceId">
/// The calling browser's identifier, when one called. A confidential client
/// exchanging a code server-side sends none, and the session is recorded without
/// a browser — but a public SPA completing PKCE in the browser does, and its
/// session belongs under the same browser as the rest of that user's.
/// </param>
/// <param name="ClientAssertionType">
/// The <c>client_assertion_type</c> of a server-side application authenticating with its sign-in
/// key (<c>private_key_jwt</c>, OI-171); null from a public client.
/// </param>
/// <param name="ClientAssertion">The signed <c>client_assertion</c>; null from a public client.</param>
/// <param name="Resource">
/// The RFC 8707 <c>resource</c> parameter (OI-293 P1), or null. When present for an application
/// that has a resource address, it must equal that address, or the code is refused unspent.
/// </param>
/// <param name="ResourceRepeated">Whether the request carried <c>resource</c> more than once.</param>
public record ExchangeAuthorizationCodeCommand(
    string? Code,
    string? RedirectUri,
    string? ClientId,
    string? CodeVerifier,
    string? IpAddress,
    string? UserAgent,
    string? DeviceId = null,
    string? ClientAssertionType = null,
    string? ClientAssertion = null,
    string? Resource = null,
    bool ResourceRepeated = false) : IRequest<ErrorOr<OAuthTokenResponse>>;

/// <summary>
/// OAuth 2.0 token endpoint response (RFC 6749 §5.1). Property names are pinned
/// to the spec's snake_case so standard OAuth clients can parse it.
/// </summary>
public record OAuthTokenResponse
{
    [JsonPropertyName("access_token")]
    public required string AccessToken { get; init; }

    [JsonPropertyName("token_type")]
    public string TokenType { get; init; } = "Bearer";

    [JsonPropertyName("expires_in")]
    public required int ExpiresIn { get; init; }

    [JsonPropertyName("refresh_token")]
    public required string RefreshToken { get; init; }

    [JsonPropertyName("refresh_expires_in")]
    public required int RefreshExpiresIn { get; init; }

    /// <summary>
    /// The scopes actually granted, space-delimited (RFC 6749 §5.1): what the
    /// request asked for that the application is allowed, plus <c>openid</c>.
    /// Set for every application grant, by the code exchange and by the refresh.
    /// </summary>
    [JsonPropertyName("scope")]
    public string? Scope { get; init; }

    /// <summary>
    /// The token-exchange grant's <c>issued_token_type</c> (RFC 8693 §2.2.1), so the token
    /// endpoint's documented answer names it (OI-293). Never set by the other grants, and left out
    /// of their answers when null. The exchange's answer carries no refresh token.
    /// </summary>
    [JsonPropertyName("issued_token_type")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IssuedTokenType { get; init; }
}
