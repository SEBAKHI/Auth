using Auth.Application.DTOs;
using Auth.Domain.Enums;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Applications.UpdateApplication;

/// <summary>
/// Command to update an existing application.
/// </summary>
/// <param name="RequireTwoFactor">
/// Whether the application requires two-step verification (S23). Null leaves it UNCHANGED:
/// a body that omits it must not switch the requirement off. A change is audited.
/// </param>
/// <param name="AccessMode">
/// Who may sign in: everyone, or the invitation list. Null leaves it UNCHANGED, for the same
/// reason: an omitted field used to close the application down.
/// </param>
/// <param name="AllowedScopes">
/// The OAuth scopes the application may be granted beyond <c>openid</c>. Null
/// leaves them UNCHANGED, like <c>RedirectUris</c>: a client built before the
/// field existed sends none, and must not strip an application's scopes by
/// renaming it. An empty list clears them to <c>openid</c> only.
/// </param>
/// <param name="AllowOrganizationCreation">
/// Whether the application may ask for the user's organization to be created.
/// Null leaves it UNCHANGED (the logo upload re-sends the body without it).
/// </param>
/// <param name="OrganizationCreatorRoleId">
/// The application role granted inside an organization the step creates or
/// sets up. Null leaves it UNCHANGED; the empty GUID clears it.
/// </param>
/// <param name="PostLogoutRedirectUris">
/// Where the end-session endpoint may send the browser back after signing out.
/// Null leaves the list UNCHANGED, like <c>RedirectUris</c>; an empty list
/// clears it.
/// </param>
/// <param name="ConfidentialRedirectUris">
/// The server-side redirect URIs (OI-171): a code issued to one of them is redeemable only with
/// the application's sign-in key. Null leaves the list UNCHANGED, like <c>RedirectUris</c>; an
/// empty list clears it.
/// </param>
/// <param name="InitiateLoginUri">
/// The address in the application that starts its own sign-in (OI-192). Null leaves it
/// UNCHANGED, like <c>LogoUrlDark</c>: the field arrived after this contract was published,
/// and the console's logo uploads re-send the body without it. The empty string removes it.
/// </param>
/// <param name="BackchannelLogoutUri">
/// Where this server posts a logout token when one of the application's sessions ends
/// (OI-155 PR B2). Null leaves it UNCHANGED, like <c>InitiateLoginUri</c>: an older client
/// that does not send it cannot strip it. The empty string removes it, and the application is
/// told nothing more.
/// </param>
/// <param name="ResourceUri">
/// The address of the protected resource the application is the client of (RFC 8707 resource
/// indicator, OI-293 P1). Null leaves it UNCHANGED, like <c>BackchannelLogoutUri</c>; the empty
/// string removes it, and the <c>resource</c> parameter is ignored again.
/// </param>
/// <param name="DefaultMemberRoleId">
/// The role of this application every person receives once when they enter it while it is open
/// to everyone (OI-293 P3). Null leaves it UNCHANGED, like <c>OrganizationCreatorRoleId</c> (the
/// logo upload re-sends the body without it); the empty GUID clears it.
/// </param>
/// <param name="FaviconUrl">
/// The icon the browser tab shows on the application's sign-in pages (OI-353). Null leaves it
/// UNCHANGED, like <c>LogoUrlDark</c>; the empty string removes it.
/// </param>
public record UpdateApplicationCommand(
    Guid Id,
    string Name,
    string? Description = null,
    string? BaseUrl = null,
    string? LogoUrl = null,
    string? ContactEmail = null,
    bool AllowSelfRegistration = false,
    bool? RequireTwoFactor = null,
    bool RequireEmailVerification = false,
    int SessionTimeoutMinutes = 60,
    int MaxConcurrentSessions = 5,
    IReadOnlyList<string>? RedirectUris = null,
    int? ReauthenticationMaxAgeMinutes = null,
    ApplicationAccessMode? AccessMode = null,
    IReadOnlyList<string>? AllowedScopes = null,
    bool? AllowOrganizationCreation = null,
    Guid? OrganizationCreatorRoleId = null,
    string? LogoUrlDark = null,
    IReadOnlyList<string>? PostLogoutRedirectUris = null,
    IReadOnlyList<string>? ConfidentialRedirectUris = null,
    string? InitiateLoginUri = null,
    string? BackchannelLogoutUri = null,
    string? ResourceUri = null,
    Guid? DefaultMemberRoleId = null,
    string? FaviconUrl = null) : IRequest<ErrorOr<ApplicationDto>>
{
    /// <summary>
    /// The ID of the user modifying this application (for audit).
    /// </summary>
    public Guid ModifiedBy { get; init; }
}
