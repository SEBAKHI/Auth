namespace Auth.Domain.Constants;

/// <summary>
/// The OAuth token-exchange grant (RFC 8693, OI-293): a server holding a delegation key exchanges
/// the access token a person's sign-in gave its own application for a short access token in
/// another application that opened itself to it, carrying that person's own authority there and
/// naming the acting application in <c>act</c>.
/// </summary>
public static class TokenExchangeGrant
{
    /// <summary>The grant's <c>grant_type</c> (RFC 8693 §2.1).</summary>
    public const string GrantType = "urn:ietf:params:oauth:grant-type:token-exchange";

    /// <summary>
    /// The only token type this grant takes as <c>subject_token_type</c>, accepts as
    /// <c>requested_token_type</c>, and answers as <c>issued_token_type</c> (RFC 8693 §3).
    /// </summary>
    public const string AccessTokenType = "urn:ietf:params:oauth:token-type:access_token";

    /// <summary>
    /// The longest an exchanged token lives; it never outlives the token it was exchanged for
    /// either. A code constant, not a setting (OI-293 P2b, D2): an exchanged token cannot be
    /// revoked by itself, so this is how long a sign-out, a revoked delegation key or a closed
    /// application takes to reach a token already issued.
    /// </summary>
    public static readonly TimeSpan MaxTokenLifetime = TimeSpan.FromMinutes(5);
}
