using Auth.Domain.Enums;

namespace Auth_API.Modules.ApplicationManagement.Contracts;

/// <summary>
/// Note the absence of an IsActive field, on this contract and on the update
/// one: switching an application off is its own endpoint. A full-object PUT
/// assembled from possibly stale client state must never be able to switch a
/// deactivated application back on as a side effect of, say, uploading a logo.
/// <para>
/// <c>AllowSelfRegistration</c> is accepted and stored but has NO EFFECT: no
/// registration path reads it, and none can — sign-up carries no application
/// identity. Whether strangers may create accounts is a server-wide policy,
/// <c>Registration:AllowSelfRegistration</c> in system settings. The field
/// stays on the contract so existing integrations do not break.
/// </para>
/// <para>
/// <c>AllowedScopes</c> lists the OAuth scopes the application may be granted
/// beyond <c>openid</c> (<c>profile</c>, <c>email</c>, <c>phone</c>). Null or
/// absent means none.
/// </para>
/// <para>
/// <c>PostLogoutRedirectUris</c> lists where the end-session endpoint may send
/// the browser back after signing out (<c>post_logout_redirect_uri</c>), under
/// the same rules as <c>RedirectUris</c>. Null or absent means none.
/// </para>
/// <para>
/// <c>ConfidentialRedirectUris</c> lists the application's server-side redirect
/// URIs (OI-171): a code issued to one of them is redeemable only by a request
/// that authenticates the application with its sign-in key. Same rules; an
/// address may not also be in <c>RedirectUris</c>. Null or absent means none.
/// </para>
/// <para>
/// <c>AllowOrganizationCreation</c> and <c>OrganizationCreatorRoleId</c> stay off
/// at creation: the creator role must be one of this application's roles, and
/// none exists yet, so a true or a role id is refused with
/// <c>Application.OrganizationCreatorRoleInvalid</c>. Switch it on with an update.
/// </para>
/// <para>
/// <c>DefaultMemberRoleId</c> (OI-293 P3) stays unset at creation for the same reason: a role id is
/// refused with <c>Application.DefaultMemberRoleInvalid</c>. Name it with an update.
/// </para>
/// <para>
/// <c>InitiateLoginUri</c> is the address in the application that starts its own
/// sign-in, where an invitee is sent after accepting an invitation that gave them
/// one of its roles: absolute https (http on localhost only), no fragment, no user
/// information, at most 500 characters. Null, absent or blank means none.
/// </para>
/// <para>
/// <c>FaviconUrl</c> is the icon of the browser tab on the application's sign-in pages
/// (OI-353), under the same rule as the logos. Null, absent or empty means none.
/// </para>
/// </summary>
public record CreateApplicationRequest(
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
    string? FaviconUrl = null);
