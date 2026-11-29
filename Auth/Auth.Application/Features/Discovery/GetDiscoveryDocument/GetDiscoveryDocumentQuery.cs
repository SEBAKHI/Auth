using System.Text.Json.Serialization;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Discovery.GetDiscoveryDocument;

/// <summary>
/// Query to retrieve the OpenID Connect Discovery Document.
/// </summary>
public record GetDiscoveryDocumentQuery(string BaseUrl) : IRequest<ErrorOr<DiscoveryDocumentDto>>;

/// <summary>
/// OpenID Connect Discovery Document response.
/// Property names are pinned to the exact RFC 8414 / OIDC Discovery metadata names:
/// standard clients (including Auth.Sdk's JwtBearer metadata retriever) only recognize
/// the snake_case names, so the API's global camelCase policy must not apply here.
/// Nullable members are omitted from the response while the capability is unimplemented.
/// </summary>
public record DiscoveryDocumentDto
{
    [JsonPropertyName("issuer")]
    public required string Issuer { get; init; }

    [JsonPropertyName("jwks_uri")]
    public required string JwksUri { get; init; }

    [JsonPropertyName("authorization_endpoint")]
    public string? AuthorizationEndpoint { get; init; }

    [JsonPropertyName("token_endpoint")]
    public required string TokenEndpoint { get; init; }

    [JsonPropertyName("userinfo_endpoint")]
    public string? UserinfoEndpoint { get; init; }

    [JsonPropertyName("end_session_endpoint")]
    public string? EndSessionEndpoint { get; init; }

    [JsonPropertyName("revocation_endpoint")]
    public string? RevocationEndpoint { get; init; }

    /// <summary>
    /// Not a registered metadata name: this provider's own (OI-183), as PingFederate advertises its
    /// back-channel session revocation under <c>ping_revoked_sris_endpoint</c>. Where a server-side
    /// application, with its sign-in key and the session's bound refresh token, signs the person
    /// out of its session and of the browser's single sign-on session, with no confirmation page.
    /// A client that finds no such member is talking to a provider without it, and keeps sending
    /// the browser to <see cref="EndSessionEndpoint"/>.
    /// </summary>
    [JsonPropertyName("server_end_session_endpoint")]
    public string? ServerEndSessionEndpoint { get; init; }

    /// <summary>
    /// Left unset on purpose: introspection answers only an application's own server, which
    /// authenticates with its machine token (OI-128 PR B), not the client libraries that read this
    /// document. Dropped when null whatever the serializer's defaults, because a client library treats a
    /// listed endpoint, even a null one, as one it may try.
    /// </summary>
    [JsonPropertyName("introspection_endpoint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IntrospectionEndpoint { get; init; }

    [JsonPropertyName("response_types_supported")]
    public IReadOnlyList<string> ResponseTypesSupported { get; init; } = [];

    [JsonPropertyName("subject_types_supported")]
    public IReadOnlyList<string> SubjectTypesSupported { get; init; } = [];

    [JsonPropertyName("id_token_signing_alg_values_supported")]
    public IReadOnlyList<string>? IdTokenSigningAlgValuesSupported { get; init; }

    [JsonPropertyName("token_endpoint_auth_methods_supported")]
    public IReadOnlyList<string> TokenEndpointAuthMethodsSupported { get; init; } = [];

    /// <summary>
    /// The JWS algorithms accepted for a <c>private_key_jwt</c> client assertion (RFC 8414 §2):
    /// ES256 only (OI-128).
    /// </summary>
    [JsonPropertyName("token_endpoint_auth_signing_alg_values_supported")]
    public IReadOnlyList<string>? TokenEndpointAuthSigningAlgValuesSupported { get; init; }

    [JsonPropertyName("scopes_supported")]
    public IReadOnlyList<string>? ScopesSupported { get; init; }

    [JsonPropertyName("claims_supported")]
    public IReadOnlyList<string> ClaimsSupported { get; init; } = [];

    [JsonPropertyName("grant_types_supported")]
    public IReadOnlyList<string> GrantTypesSupported { get; init; } = [];

    [JsonPropertyName("code_challenge_methods_supported")]
    public IReadOnlyList<string>? CodeChallengeMethodsSupported { get; init; }

    /// <summary>
    /// The prompt values the authorize endpoint honours. Advertised only now that
    /// both are actually enforced server-side: <c>login</c> demands a fresh
    /// authentication and verifies one happened, and <c>none</c> returns
    /// <c>login_required</c> instead of redirecting to a login page a silent
    /// request cannot display. <c>consent</c> and <c>select_account</c> stay
    /// unlisted because there is no screen behind either.
    /// </summary>
    [JsonPropertyName("prompt_values_supported")]
    public IReadOnlyList<string>? PromptValuesSupported { get; init; }

    /// <summary>
    /// The languages the sign-in and sign-out pages can show in (OpenID Connect
    /// Discovery §3): the <c>ui_locales</c> values that are honoured. Any other
    /// value shows the pages in English.
    /// </summary>
    [JsonPropertyName("ui_locales_supported")]
    public IReadOnlyList<string>? UiLocalesSupported { get; init; }

    /// <summary>
    /// Whether this server posts a logout token to an application's registered address when one
    /// of its sessions ends (OpenID Connect Back-Channel Logout 1.0 §2.1, OI-155 PR B2).
    /// </summary>
    [JsonPropertyName("backchannel_logout_supported")]
    public bool BackchannelLogoutSupported { get; init; }

    /// <summary>
    /// Whether the logout token carries <c>sid</c> (§2.1). This server issues no ID token: the
    /// <c>sid</c> is the one the application's access tokens of that session carry.
    /// </summary>
    [JsonPropertyName("backchannel_logout_session_supported")]
    public bool BackchannelLogoutSessionSupported { get; init; }
}
