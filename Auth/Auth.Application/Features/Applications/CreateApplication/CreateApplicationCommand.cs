using Auth.Application.DTOs;
using Auth.Domain.Enums;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Applications.CreateApplication;

/// <summary>
/// Command to create a new application.
/// </summary>
/// <param name="AllowedScopes">
/// The OAuth scopes the application may be granted beyond <c>openid</c>. Null or
/// absent means none (openid only); <c>openid</c> may be named and changes nothing.
/// </param>
/// <param name="AllowOrganizationCreation">
/// Accepted for symmetry with update and always refused when true: the creator
/// role must be one of this application's roles, and none exists before the
/// application does. Switch it on with an update.
/// </param>
/// <param name="OrganizationCreatorRoleId">Refused for the same reason when set.</param>
/// <param name="DefaultMemberRoleId">
/// Accepted for symmetry with update and refused when set (OI-293 P3): the default role for
/// members must be one of this application's roles, and none exists before the application does.
/// </param>
/// <param name="PostLogoutRedirectUris">
/// Where the end-session endpoint may send the browser back after signing out.
/// Null or absent means none.
/// </param>
/// <param name="ConfidentialRedirectUris">
/// The server-side redirect URIs (OI-171): a code issued to one of them is redeemable only with
/// the application's sign-in key. Null or absent means none.
/// </param>
/// <param name="InitiateLoginUri">
/// The address in the application that starts its own sign-in, where an invitee is sent
/// after accepting an invitation that gave them one of its roles (OI-192). Null, absent or
/// blank means none.
/// </param>
/// <param name="BackchannelLogoutUri">
/// Where this server posts a logout token when one of the application's sessions ends
/// (OpenID Connect Back-Channel Logout 1.0, OI-155 PR B2). Null, absent or blank means none:
/// the application is not told.
/// </param>
/// <param name="ResourceUri">
/// The address of the protected resource the application is the client of (RFC 8707 resource
/// indicator, OI-293 P1): sign-in is then accepted only when it names exactly this address.
/// Null, absent or blank means none.
/// </param>
/// <param name="FaviconUrl">
/// The icon the browser tab shows on the application's sign-in pages (OI-353). Null, absent or
/// empty means none.
/// </param>
public record CreateApplicationCommand(
    string Code,
    string Name,
    string? Description = null,
    string? BaseUrl = null,
    string? LogoUrl = null,
    string? ContactEmail = null,
    bool AllowSelfRegistration = false,
    bool RequireTwoFactor = false,
    bool RequireEmailVerification = false,
    int SessionTimeoutMinutes = 60,
    int MaxConcurrentSessions = 5,
    IReadOnlyList<string>? RedirectUris = null,
    int? ReauthenticationMaxAgeMinutes = null,
    ApplicationAccessMode AccessMode = ApplicationAccessMode.Restricted,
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
    /// The ID of the user creating this application (for audit).
    /// </summary>
    public Guid CreatedBy { get; init; }
}
