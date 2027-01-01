using Auth.Domain.Constants;
using ErrorOr;

namespace Auth.Domain.Errors;

/// <summary>
/// Domain errors related to application operations.
/// </summary>
public static class ApplicationErrors
{
    public static Error NotFound(Guid applicationId) => Error.NotFound(
        code: "Application.NotFound",
        description: $"Application with ID '{applicationId}' was not found.",
        metadata: new() { ["args"] = new object[] { applicationId } });

    public static Error NotFoundByCode(string code) => Error.NotFound(
        code: "Application.NotFoundByCode",
        description: $"Application with code '{code}' was not found.",
        metadata: new() { ["args"] = new object[] { code } });

    public static Error DuplicateCode(string code) => Error.Conflict(
        code: "Application.DuplicateCode",
        description: $"An application with code '{code}' already exists.",
        metadata: new() { ["args"] = new object[] { code } });

    public static Error HasActiveUsers => Error.Conflict(
        code: "Application.HasActiveUsers",
        description: "Cannot delete application with active user assignments.");

    public static Error HasActiveOrganizations => Error.Conflict(
        code: "Application.HasActiveOrganizations",
        description: "Cannot delete application that is enabled for organizations.");

    public static Error ApplicationInactive => Error.Forbidden(
        code: "Application.Inactive",
        description: "This application is currently inactive.");

    /// <summary>
    /// The sign-in gate's refusal. Deliberately generic: it names neither the
    /// user, nor the application, nor why access was refused, so it cannot be
    /// used to probe who is entitled to what. The specifics go to the server log.
    /// </summary>
    public static Error AccessDenied => Error.Forbidden(
        code: "Application.AccessDenied",
        description: "You do not have access to this application.");

    /// <summary>
    /// The application requires two-step verification, and the sign-in behind this code
    /// exchange or refresh did not prove it (S23, AM5 and AM6). Raised only while
    /// <c>IdentityProvider:ApplicationMfaEnforcement</c> is <c>Enforce</c>. The client
    /// starts a new authorization: the authorize endpoint sends the person to sign in with
    /// their second step. It names no user and no factor.
    /// </summary>
    public static Error TwoFactorRequired => Error.Forbidden(
        code: "Application.TwoFactorRequired",
        description: "This application requires two-factor authentication. Sign in again from the application.");

    public static Error UserAccessAlreadyGranted(Guid userId) => Error.Conflict(
        code: "Application.UserAccessAlreadyGranted",
        description: $"User '{userId}' already has access to this application.",
        metadata: new() { ["args"] = new object[] { userId } });

    public static Error UserAccessNotFound(Guid userId) => Error.NotFound(
        code: "Application.UserAccessNotFound",
        description: $"User '{userId}' does not have granted access to this application.",
        metadata: new() { ["args"] = new object[] { userId } });

    /// <summary>
    /// A restricted application admits only the users on its invitation list, so
    /// it can never have enabled organizations. Guards the rule from the
    /// enablement side; <see cref="HasActiveOrganizations"/> guards it from the
    /// access-mode side.
    /// </summary>
    public static Error RestrictedCannotBeEnabledForOrganization => Error.Validation(
        code: "Application.RestrictedCannotBeEnabledForOrganization",
        description: "This application is restricted to individually invited users and cannot be enabled for an organization.");

    /// <summary>
    /// The same invariant seen from the access-mode side. Distinct from
    /// <see cref="HasActiveOrganizations"/> because that one says "cannot
    /// delete", and an administrator reading it while changing who may sign in
    /// would have no idea what they were being told.
    /// </summary>
    public static Error CannotRestrictWithActiveOrganizations => Error.Conflict(
        code: "Application.CannotRestrictWithActiveOrganizations",
        description: "Disable this application for its organizations before restricting it to individually invited users.");

    public static Error InvalidCode(string code) => Error.Validation(
        code: "Application.InvalidCode",
        description: $"Application code '{code}' is invalid. Use uppercase alphanumeric characters and underscores only.",
        metadata: new() { ["args"] = new object[] { code } });

    public static Error CodeTooShort => Error.Validation(
        code: "Application.CodeTooShort",
        description: "Application code must be at least 2 characters long.");

    public static Error CodeTooLong => Error.Validation(
        code: "Application.CodeTooLong",
        description: "Application code cannot exceed 50 characters.");

    public static Error InvalidSessionTimeout => Error.Validation(
        code: "Application.InvalidSessionTimeout",
        description: "Session timeout must be between 1 and 1440 minutes (24 hours).");

    public static Error InvalidMaxConcurrentSessions => Error.Validation(
        code: "Application.InvalidMaxConcurrentSessions",
        description: "Maximum concurrent sessions must be between 1 and 100.");

    public static Error NotEnabledForOrganization => Error.NotFound(
        code: "Application.NotEnabledForOrganization",
        description: "This application is not enabled for this organization.");

    public static Error AlreadyEnabledForOrganization => Error.Conflict(
        code: "Application.AlreadyEnabledForOrganization",
        description: "This application is already enabled for this organization.");

    // Request-validation rules (ADR 0001): validators declare these with
    // WithErrorCode, and the validation behavior carries the offending property.

    public static readonly Error AccessModeInvalid = Error.Validation(
        code: "Application.AccessModeInvalid",
        description: "The access mode is not recognized.");

    public static readonly Error AccessNoteTooLong = Error.Validation(
        code: "Application.AccessNoteTooLong",
        description: "Note must not exceed 500 characters.");

    public static readonly Error AllowedScopesInvalid = Error.Validation(
        code: "Application.AllowedScopesInvalid",
        description: $"Each allowed scope must be one of: {string.Join(", ", OAuthScopes.Supported)}.");

    /// <summary>
    /// An appearance's list of the application's own choices names something that is not one of
    /// them (<see cref="ValueObjects.ThemeOwnChoices.AllNames"/>).
    /// </summary>
    public static Error AppearanceChoiceUnknown(string? name) => Error.Validation(
        code: "Application.AppearanceChoiceUnknown",
        description: $"'{name}' is not a choice of an application's appearance. Choose from: {string.Join(", ", ValueObjects.ThemeOwnChoices.AllNames)}.",
        metadata: new() { ["args"] = new object[] { name ?? string.Empty } });

    /// <summary>
    /// An application's own appearance was switched on with none to show: neither sent nor saved
    /// before. The validator raises it for a request; the entity, for any other caller.
    /// </summary>
    public static readonly Error AppearanceThemeRequired = Error.Validation(
        code: "Application.AppearanceThemeRequired",
        description: "Switching the application's own appearance on needs an appearance: send the theme with it.");

    public static readonly Error BaseUrlTooLong = Error.Validation(
        code: "Application.BaseUrlTooLong",
        description: "URL must not exceed 500 characters.");

    public static readonly Error IdRequired = Error.Validation(
        code: "Application.IdRequired",
        description: "Application ID is required.");

    // The address invitees are sent to after accepting: the same scheme rule as a redirect
    // URI, since the browser lands there the same way, and no user information, which only
    // ever serves to make an address read as another host.
    public static readonly Error InitiateLoginUriInvalid = Error.Validation(
        code: "Application.InitiateLoginUriInvalid",
        description: "The initiate login URI must be an absolute https URL (http allowed for localhost only) without a fragment or user information.");

    // Where this server posts logout tokens (OI-155 PR B2): the initiate-login URI's rule plus
    // printable ASCII, and the length under the same code, since the field is new.
    public static readonly Error BackchannelLogoutUriInvalid = Error.Validation(
        code: "Application.BackchannelLogoutUriInvalid",
        description: "The back-channel logout URI must be an absolute https URL (http allowed for localhost only) of at most 500 printable ASCII characters, without a fragment or user information.");

    // The application's resource address (OI-293 P1, RFC 8707): the back-channel logout address's
    // rule, under its own code so the failure names the right field.
    public static readonly Error ResourceUriInvalid = Error.Validation(
        code: "Application.ResourceUriInvalid",
        description: "The resource URI must be an absolute https URL (http allowed for localhost only) of at most 500 printable ASCII characters, without a fragment or user information.");

    // One resource address names one application (OI-293 P1): a token for it then names its
    // client. A deleted application keeps its address, as it keeps its code.
    public static readonly Error ResourceUriInUse = Error.Conflict(
        code: "Application.ResourceUriInUse",
        description: "Another application already has this resource URI.");

    // Delegated access (OI-293, OAuth token exchange): an application can be opened only to an
    // actor application, one that is active, not deleted, not the target itself, and holds an
    // active delegation key. One code for every way the actor falls short, so the answer does
    // not tell a caller which applications exist.
    public static readonly Error DelegationActorInvalid = Error.Validation(
        code: "Application.DelegationActorInvalid",
        description: "The chosen application cannot act for users here: it must be another active application that holds an active delegation key.");

    // Owner decision Q6 (a), OI-293: an application that demands a recent sign-in (its
    // re-authentication window) cannot be reached through delegation while the window is set,
    // because a delegated token never proves how recently the person signed in.
    public static readonly Error DelegationBlockedByReauthenticationWindow = Error.Conflict(
        code: "Application.DelegationBlockedByReauthenticationWindow",
        description: "This application demands a recent sign-in, so it cannot be opened to delegated access while its re-authentication window is set.");

    // OI-309: a pair's rate limit, the requests per minute the actor's server may send for one
    // person, is a whole number from 1 to 100,000, or null for no limit.
    public static readonly Error DelegationRequestLimitInvalid = Error.Validation(
        code: "Application.DelegationRequestLimitInvalid",
        description: "The rate limit must be a whole number of requests per minute from 1 to 100,000, or empty for no limit.");

    // OI-309: a rate limit is set on an open pair only. Setting one never opens a pair, so a limit
    // saved from a stale page cannot re-open a pair another administrator has just closed.
    public static readonly Error DelegationNotOpen = Error.Conflict(
        code: "Application.DelegationNotOpen",
        description: "This application is not open to the acting application, so it has no rate limit to change. Open it first.");

    public static readonly Error InitiateLoginUriTooLong = Error.Validation(
        code: "Application.InitiateLoginUriTooLong",
        description: "URL must not exceed 500 characters.");

    public static readonly Error LogoUrlTooLong = Error.Validation(
        code: "Application.LogoUrlTooLong",
        description: "URL must not exceed 500 characters.");

    public static readonly Error LogoUrlDarkTooLong = Error.Validation(
        code: "Application.LogoUrlDarkTooLong",
        description: "URL must not exceed 500 characters.");

    public static readonly Error FaviconUrlTooLong = Error.Validation(
        code: "Application.FaviconUrlTooLong",
        description: "URL must not exceed 500 characters.");

    public static readonly Error MaxConcurrentSessionsNotPositive = Error.Validation(
        code: "Application.MaxConcurrentSessionsNotPositive",
        description: "Maximum concurrent sessions must be greater than 0.");

    public static readonly Error ReauthenticationMaxAgeOutOfRange = Error.Validation(
        code: "Application.ReauthenticationMaxAgeOutOfRange",
        description: "Re-authentication max age must be between 1 and 10080 minutes.");

    public static readonly Error OrganizationCreatorRoleInvalid = Error.Validation(
        code: "Application.OrganizationCreatorRoleInvalid",
        description: "Organization creation needs a creator role: an active role of this application that carries at least one permission.");

    public static readonly Error DefaultMemberRoleInvalid = Error.Validation(
        code: "Application.DefaultMemberRoleInvalid",
        description: "The default role for members must be an active role of this application that carries at least one permission.");

    public static readonly Error RedirectUriInvalid = Error.Validation(
        code: "Application.RedirectUriInvalid",
        description: "Each redirect URI must be an absolute https URL (http allowed for localhost only) without a fragment, up to 500 characters, in printable ASCII without spaces (percent-encode other characters).");

    public static readonly Error RedirectUrisTooMany = Error.Validation(
        code: "Application.RedirectUrisTooMany",
        description: "At most 20 redirect URIs are allowed.");

    // Their own codes, not the redirect-URI ones: a single failure carries no
    // pointer (ADR 0001), so a shared code would name the wrong list.
    public static readonly Error PostLogoutRedirectUriInvalid = Error.Validation(
        code: "Application.PostLogoutRedirectUriInvalid",
        description: "Each post-logout redirect URI must be an absolute https URL (http allowed for localhost only) without a fragment, up to 500 characters, in printable ASCII without spaces (percent-encode other characters).");

    public static readonly Error PostLogoutRedirectUrisTooMany = Error.Validation(
        code: "Application.PostLogoutRedirectUrisTooMany",
        description: "At most 20 post-logout redirect URIs are allowed.");

    // OI-171: the server-side list has its own codes, like the post-logout list, because a single
    // failure carries no pointer (ADR 0001) and a shared code would name the wrong list.
    public static readonly Error ConfidentialRedirectUriInvalid = Error.Validation(
        code: "Application.ConfidentialRedirectUriInvalid",
        description: "Each server-side redirect URI must be an absolute https URL (http allowed for localhost only) without a fragment, up to 500 characters, in printable ASCII without spaces (percent-encode other characters).");

    public static readonly Error ConfidentialRedirectUrisTooMany = Error.Validation(
        code: "Application.ConfidentialRedirectUrisTooMany",
        description: "At most 20 server-side redirect URIs are allowed.");

    /// <summary>
    /// An address is both a public and a server-side redirect URI (OI-171): the authorize request
    /// could not tell whether its code may be redeemed without the application's key.
    /// </summary>
    public static readonly Error RedirectUriInBothLists = Error.Validation(
        code: "Application.RedirectUriInBothLists",
        description: "A redirect URI cannot be both a public and a server-side redirect URI. Keep it in one list.");

    public static readonly Error SessionTimeoutNotPositive = Error.Validation(
        code: "Application.SessionTimeoutNotPositive",
        description: "Session timeout must be greater than 0.");
}
