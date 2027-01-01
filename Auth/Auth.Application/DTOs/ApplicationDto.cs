using Auth.Domain.Enums;

namespace Auth.Application.DTOs;

/// <summary>
/// Data transfer object for application information.
/// </summary>
public class ApplicationDto
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? BaseUrl { get; set; }
    public string? LogoUrl { get; set; }

    /// <summary>
    /// Public URL of the dark-mode logo, or null when the application has one
    /// logo for both modes (clients fall back to the light-mode logo).
    /// </summary>
    public string? LogoUrlDark { get; set; }

    /// <summary>
    /// Public URL of the icon the browser tab shows on the application's sign-in pages, or null
    /// when it has none of its own (the page shows its logo of the current mode).
    /// </summary>
    public string? FaviconUrl { get; set; }

    /// <summary>
    /// The address in the application that starts its own sign-in, where an invitee is
    /// sent after accepting an invitation that gave them one of its roles; null when none.
    /// </summary>
    public string? InitiateLoginUri { get; set; }
    /// <summary>
    /// Where this server posts a logout token when one of the application's sessions ends
    /// (OpenID Connect Back-Channel Logout 1.0, OI-155 PR B2); null when the application is not told.
    /// </summary>
    public string? BackchannelLogoutUri { get; set; }
    /// <summary>
    /// The address of the protected resource the application is the client of (RFC 8707 resource
    /// indicator, OI-293 P1): sign-in is accepted only when it names exactly this address; null
    /// when none.
    /// </summary>
    public string? ResourceUri { get; set; }
    public string? ContactEmail { get; set; }

    /// <summary>
    /// Whether the application is switched on. Off means nobody signs in,
    /// whatever <see cref="AccessMode"/> says. Changed through the dedicated
    /// activate/deactivate endpoints, never through an update.
    /// </summary>
    public bool IsActive { get; set; }

    /// <summary>
    /// Who may sign in while the application is on: everyone on the platform,
    /// or only individually invited users.
    /// </summary>
    public ApplicationAccessMode AccessMode { get; set; }

    /// <summary>
    /// Stored, never enforced — see <see cref="Auth.Domain.Entities.Application"/>.
    /// The switch that works is <c>Registration:AllowSelfRegistration</c>.
    /// </summary>
    public bool AllowSelfRegistration { get; set; }
    public bool RequireTwoFactor { get; set; }
    public bool RequireEmailVerification { get; set; }
    public int SessionTimeoutMinutes { get; set; }
    public int MaxConcurrentSessions { get; set; }

    /// <summary>
    /// Step-up re-authentication threshold in minutes. When set, an OAuth
    /// authorize request for this app is only honored if the user signed in
    /// within this window; an older SSO session forces a fresh login. Null
    /// (the default) disables step-up.
    /// </summary>
    public int? ReauthenticationMaxAgeMinutes { get; set; }

    /// <summary>
    /// Exact-match allowlist of OAuth redirect URIs (authorization-code flow).
    /// Populated on single-application reads; empty in paged lists.
    /// </summary>
    public List<string> RedirectUris { get; set; } = [];

    /// <summary>
    /// Exact-match allowlist of addresses the end-session endpoint may send the
    /// browser back to after signing out (<c>post_logout_redirect_uri</c>).
    /// Populated on single-application reads; empty in paged lists.
    /// </summary>
    public List<string> PostLogoutRedirectUris { get; set; } = [];

    /// <summary>
    /// Exact-match allowlist of the application's server-side redirect URIs (OI-171): a code
    /// issued to one of them is redeemable only with the application's sign-in key.
    /// Populated on single-application reads; empty in paged lists.
    /// </summary>
    public List<string> ConfidentialRedirectUris { get; set; } = [];

    /// <summary>
    /// The OAuth scopes the application may be granted beyond <c>openid</c>,
    /// which every application has, in canonical order. Empty means openid only.
    /// Populated on every read, the paged list included.
    /// </summary>
    public List<string> AllowedScopes { get; set; } = [];

    /// <summary>
    /// Whether the application may ask for the signed-in user's organization to
    /// be created (authorize with <c>create_organization=true</c>). Populated on
    /// every read, the paged list included.
    /// </summary>
    public bool AllowOrganizationCreation { get; set; }

    /// <summary>
    /// The application role granted inside an organization created or set up by
    /// that step; null when none is chosen.
    /// </summary>
    public Guid? OrganizationCreatorRoleId { get; set; }

    /// <summary>
    /// The role of this application every person receives once when they enter it while it is
    /// open to everyone (OI-293 P3); null when none is named.
    /// </summary>
    public Guid? DefaultMemberRoleId { get; set; }

    /// <summary>
    /// Whether <see cref="Theme"/> replaces the platform's appearance on the accounts pages this
    /// application sends people to. Changed through the dedicated appearance endpoint, never
    /// through an update.
    /// </summary>
    public bool ThemeEnabled { get; set; }

    /// <summary>
    /// The application's own appearance, kept while <see cref="ThemeEnabled"/> is off; null when
    /// none was ever saved.
    /// </summary>
    public PlatformThemeDto? Theme { get; set; }

    /// <summary>
    /// The names of the choices of <see cref="Theme"/> that are the application's own; the rest
    /// follow the platform's appearance. Null while it was saved before the list existed: every
    /// choice is its own.
    /// </summary>
    public IReadOnlyList<string>? ThemeOwnChoices { get; set; }

    /// <summary>
    /// The height in pixels the logo is shown at on the application's sign-in pages, or null
    /// while none is chosen (<c>LogoHeights.ApplicationDefaultPx</c> applies). Changed through
    /// the dedicated logo-height endpoint, never through an update.
    /// </summary>
    public int? LogoHeightPx { get; set; }

    /// <summary>
    /// Whether the application's sign-in pages have the panel beside the form. While false they
    /// have none, whatever design is active. Changed through the dedicated login-panel endpoint,
    /// never through an update.
    /// </summary>
    public bool LoginPanelShown { get; set; }

    /// <summary>
    /// Whether the platform's logo stands on those pages while they have no panel; without effect
    /// while <see cref="LoginPanelShown"/> is true. Changed through the same endpoint.
    /// </summary>
    public bool LoginPlatformLogoShown { get; set; }

    public DateTime CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }

    /// <summary>Display name of the creating user; null when unresolved.</summary>
    public string? CreatedByName { get; set; }

    public DateTime? ModifiedAt { get; set; }
    public Guid? ModifiedBy { get; set; }

    /// <summary>Display name of the last modifying user; null when unresolved.</summary>
    public string? ModifiedByName { get; set; }
}

/// <summary>
/// Paginated result for applications.
/// </summary>
public class PagedApplicationsDto
{
    public IReadOnlyList<ApplicationDto> Applications { get; set; } = [];
    public int TotalCount { get; set; }
    public int PageNumber { get; set; }
    public int PageSize { get; set; }
    public int TotalPages => (int)Math.Ceiling(TotalCount / (double)PageSize);
    public bool HasPreviousPage => PageNumber > 1;
    public bool HasNextPage => PageNumber < TotalPages;
}

/// <summary>
/// An application's own appearance as saved: the switch and the choices.
/// </summary>
public class ApplicationAppearanceDto
{
    /// <summary>Whether <see cref="Theme"/> replaces the platform's appearance on the accounts pages.</summary>
    public bool Enabled { get; set; }

    /// <summary>The saved appearance, kept while switched off; null when none was ever saved.</summary>
    public PlatformThemeDto? Theme { get; set; }

    /// <summary>As <see cref="ApplicationDto.ThemeOwnChoices"/>.</summary>
    public IReadOnlyList<string>? OwnChoices { get; set; }
}

/// <summary>
/// The height an application's logo is shown at on its sign-in pages, as saved.
/// </summary>
public class ApplicationLogoHeightDto
{
    /// <summary>The height in pixels; null while none is chosen (the default applies).</summary>
    public int? LogoHeightPx { get; set; }
}

/// <summary>
/// The panel of an application's sign-in pages, as saved.
/// </summary>
public class ApplicationLoginPanelDto
{
    /// <summary>Whether the pages have the panel beside the form.</summary>
    public bool LoginPanelShown { get; set; }

    /// <summary>Whether the platform's logo stands on the pages while they have no panel.</summary>
    public bool LoginPlatformLogoShown { get; set; }
}
