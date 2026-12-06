using System.Text.Json.Serialization;

namespace Auth.Sdk.Models;

/// <summary>
/// Result of a token introspection request (RFC 7662).
/// </summary>
public class TokenIntrospectionResult
{
    [JsonPropertyName("active")]
    public bool Active { get; set; }

    [JsonPropertyName("token_type")]
    public string? TokenType { get; set; }

    [JsonPropertyName("scope")]
    public string? Scope { get; set; }

    /// <summary>The application the token was issued to: always this one when <see cref="Active"/>.</summary>
    [JsonPropertyName("client_id")]
    public string? ClientId { get; set; }

    [JsonPropertyName("sub")]
    public string? Sub { get; set; }

    [JsonPropertyName("jti")]
    public string? Jti { get; set; }

    [JsonPropertyName("iss")]
    public string? Iss { get; set; }

    [JsonPropertyName("aud")]
    public string? Aud { get; set; }

    [JsonPropertyName("email")]
    public string? Email { get; set; }

    [JsonPropertyName("username")]
    public string? Username { get; set; }

    [JsonPropertyName("exp")]
    public long? Exp { get; set; }

    [JsonPropertyName("iat")]
    public long? Iat { get; set; }

    [JsonPropertyName("roles")]
    public string[]? Roles { get; set; }

    [JsonPropertyName("permissions")]
    public string[]? Permissions { get; set; }

    /// <summary>
    /// The party acting for the token's subject (RFC 8693 §4.1), SDK 2.3: present only for a token
    /// the AuthSystem's token-exchange grant issued, naming the application whose server acts for
    /// the person. Null for the person's own token.
    /// </summary>
    [JsonPropertyName("act")]
    [JsonIgnore] // DELIBERATE BREAK B4
    public TokenActor? Act { get; set; }
}

/// <summary>
/// An introspected token's <c>act</c> claim (RFC 8693 §4.1), SDK 2.3.
/// </summary>
public class TokenActor
{
    /// <summary>The acting party: the code of the application whose server acts for the person.</summary>
    [JsonPropertyName("sub")]
    public string? Sub { get; set; }
}
