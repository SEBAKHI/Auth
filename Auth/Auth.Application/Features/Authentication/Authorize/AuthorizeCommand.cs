using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.Authorize;

/// <summary>
/// OAuth 2.0 authorization request (authorization-code + PKCE flow).
/// Raw string inputs are validated inside the handler because OAuth prescribes
/// which failures may redirect back to the client and which must not.
/// </summary>
/// <param name="ResponseType">The OAuth response_type; only "code" is supported.</param>
/// <param name="ClientId">The application code acting as the public client id.</param>
/// <param name="RedirectUri">The requested redirect URI (must be registered).</param>
/// <param name="CodeChallenge">The PKCE S256 code challenge.</param>
/// <param name="CodeChallengeMethod">The PKCE method; only "S256" is supported.</param>
/// <param name="State">Opaque client state echoed back on the redirect.</param>
/// <param name="IdpSessionToken">The plain IdP session cookie value, if present.</param>
/// <param name="OriginalRequestUrl">
/// The full authorize URL. Used as returnTo for an accounts redirect only while
/// <c>IdentityProvider:AuthorizationRequestHandlesEnabled</c> is off; with it on,
/// the accounts page carries a handle to the stored request instead (OI-145).
/// </param>
/// <param name="IpAddress">The client's IP address.</param>
/// <param name="Prompt">The OIDC prompt parameter; a space-delimited list. "login" forces a fresh interactive re-authentication (step-up), "none" forbids any UI.</param>
/// <param name="MaxAge">The OIDC max_age parameter (seconds); an SSO session older than this must re-authenticate (step-up).</param>
/// <param name="StepUpTicket">
/// The step-up cookie value, if the browser holds one: the server's signed
/// record of having already demanded a fresh authentication, and the only thing
/// that lets it recognise that the demand was answered.
/// </param>
/// <param name="Scope">
/// The OAuth scope parameter (RFC 6749 §3.3): space-delimited scope names. An
/// unknown or malformed value is refused with <c>invalid_scope</c>; a known
/// scope the application is not allowed is dropped from the grant.
/// </param>
/// <param name="CreateOrganization">
/// The <c>create_organization</c> parameter: <c>true</c> asks that the user own
/// an organization set up for this application before a code is issued, and
/// sends them to the organization-creation page when they do not. Any other
/// value is refused with <c>invalid_request</c>.
/// </param>
/// <param name="UserAgent">
/// The browser's <c>User-Agent</c> header. Recorded on the code, so a server-side
/// application's sign-in describes the person's browser, not the server (OI-178).
/// </param>
/// <param name="UiLocales">
/// The OIDC <c>ui_locales</c> parameter: the relying party's languages, space-
/// separated, most preferred first. Shapes the accounts pages only; an unusable
/// value is dropped, never refused (<see cref="Auth.Domain.ValueObjects.PresentationHints"/>).
/// </param>
/// <param name="UiTheme">
/// The <c>ui_theme</c> parameter: <c>light</c>, <c>dark</c> or <c>system</c>, the
/// colour mode of the accounts pages. Any other value is dropped.
/// </param>
/// <param name="AppMfaTicket">
/// The <c>__Host-auth_appmfa</c> cookie value, if present: the server's signed record of
/// having sent this person to sign in for an application's two-step requirement, read
/// by the loop guard (S23, AM7 (7-4)).
/// </param>
/// <param name="Resource">
/// The RFC 8707 <c>resource</c> parameter (OI-293 P1): the protected resource the client means
/// to call, an MCP server's address. Read only for an application that has a resource address,
/// which it must then equal exactly; ignored for every other application, as before it existed.
/// </param>
/// <param name="ResourceRepeated">
/// Whether the request carried <c>resource</c> more than once. Model binding keeps only the
/// first value, so the API layer counts them; an application has one address, so a repeated
/// parameter is refused where the parameter is read.
/// </param>
public record AuthorizeCommand(
    string? ResponseType,
    string? ClientId,
    string? RedirectUri,
    string? CodeChallenge,
    string? CodeChallengeMethod,
    string? State,
    string? IdpSessionToken,
    string OriginalRequestUrl,
    string? IpAddress,
    string? Prompt = null,
    string? MaxAge = null,
    string? StepUpTicket = null,
    string? Scope = null,
    string? CreateOrganization = null,
    string? UserAgent = null,
    string? UiLocales = null,
    string? UiTheme = null,
    string? AppMfaTicket = null,
    string? Resource = null,
    bool ResourceRepeated = false) : IRequest<ErrorOr<AuthorizeResult>>;

/// <summary>
/// Where the authorize endpoint should send the browser (always a 302).
/// </summary>
public record AuthorizeResult
{
    /// <summary>
    /// Gets the absolute URL to redirect the browser to: the client's redirect
    /// URI (with code/error parameters), or an accounts page (sign-in,
    /// registration, or organization creation).
    /// </summary>
    public required string RedirectUrl { get; init; }

    /// <summary>
    /// Gets whether the redirect targets the accounts login page because no
    /// valid IdP session was presented.
    /// </summary>
    public bool IsLoginRedirect { get; init; }

    /// <summary>
    /// Gets the step-up ticket the API layer must write to the cookie, set when
    /// this response is demanding a fresh authentication.
    /// </summary>
    /// <remarks>
    /// Carried out to the controller rather than written here because cookies are
    /// an HTTP concern; the handler decides, the API layer transports — the same
    /// split the IdP session cookie already uses.
    /// </remarks>
    public string? StepUpTicketToSet { get; init; }

    /// <summary>
    /// Gets whether the API layer should expire the step-up cookie, set once a
    /// demand has been answered so the same ticket cannot answer a later one.
    /// </summary>
    public bool ClearStepUpTicket { get; init; }

    /// <summary>
    /// Gets the application two-step ticket the API layer must write to the
    /// <c>__Host-auth_appmfa</c> cookie, set when this response sends the person to sign in
    /// for an application's two-step requirement (S23).
    /// </summary>
    public string? AppMfaTicketToSet { get; init; }

    /// <summary>
    /// Gets whether the API layer should expire the <c>__Host-auth_appmfa</c> cookie: the
    /// request that raised its ticket is over, with a code or a final error.
    /// </summary>
    public bool ClearAppMfaTicket { get; init; }
}
