using Microsoft.AspNetCore.Mvc;

namespace Auth_API.Modules.Authentication.Contracts;

/// <summary>
/// OAuth 2.0 token request (RFC 6749 §4.1.3 / §6), bound from
/// application/x-www-form-urlencoded with the spec's snake_case field names.
/// </summary>
public class OAuthTokenRequest
{
    [FromForm(Name = "grant_type")]
    public string? GrantType { get; set; }

    [FromForm(Name = "code")]
    public string? Code { get; set; }

    [FromForm(Name = "redirect_uri")]
    public string? RedirectUri { get; set; }

    [FromForm(Name = "client_id")]
    public string? ClientId { get; set; }

    [FromForm(Name = "code_verifier")]
    public string? CodeVerifier { get; set; }

    [FromForm(Name = "refresh_token")]
    public string? RefreshToken { get; set; }

    /// <summary>
    /// client_credentials only (RFC 7523 §2.2): <c>urn:ietf:params:oauth:client-assertion-type:jwt-bearer</c>.
    /// The other grants never read it.
    /// </summary>
    [FromForm(Name = "client_assertion_type")]
    public string? ClientAssertionType { get; set; }

    /// <summary>client_credentials only: the assertion signed with the application's machine key.</summary>
    [FromForm(Name = "client_assertion")]
    public string? ClientAssertion { get; set; }

    /// <summary>
    /// client_credentials (RFC 6749 §4.4.2): the machine scopes asked for, space-delimited. The
    /// token-exchange grant refuses it: its token carries the subject token's scope.
    /// </summary>
    [FromForm(Name = "scope")]
    public string? Scope { get; set; }

    /// <summary>Token exchange only (RFC 8693 §2.1, OI-293): the person's access token for the acting application.</summary>
    [FromForm(Name = "subject_token")]
    public string? SubjectToken { get; set; }

    /// <summary>Token exchange only: <c>urn:ietf:params:oauth:token-type:access_token</c>, the one type exchanged.</summary>
    [FromForm(Name = "subject_token_type")]
    public string? SubjectTokenType { get; set; }

    /// <summary>Token exchange only: absent, or the access-token type, the one type issued.</summary>
    [FromForm(Name = "requested_token_type")]
    public string? RequestedTokenType { get; set; }

    /// <summary>Token exchange only, and refused when sent: the acting party is the authenticated client.</summary>
    [FromForm(Name = "actor_token")]
    public string? ActorToken { get; set; }

    /// <summary>Token exchange only, and refused when sent, as <see cref="ActorToken"/>.</summary>
    [FromForm(Name = "actor_token_type")]
    public string? ActorTokenType { get; set; }

    /// <summary>Token exchange only: the target application's code, exactly once.</summary>
    [FromForm(Name = "audience")]
    public string? Audience { get; set; }

    /// <summary>
    /// authorization_code and refresh_token (RFC 8707 §2.2, OI-293 P1): the protected resource the
    /// token is for. Optional; when sent for an application that has a resource address, it must
    /// name exactly that address, once. Ignored for every other application, and by
    /// client_credentials. The token-exchange grant refuses it: its target is named by
    /// <see cref="Audience"/> alone.
    /// </summary>
    [FromForm(Name = "resource")]
    public string? Resource { get; set; }
}
