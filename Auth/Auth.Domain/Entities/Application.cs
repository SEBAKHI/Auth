using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Primitives;
using Auth.Domain.ValueObjects;
using ErrorOr;

namespace Auth.Domain.Entities;

/// <summary>
/// Represents an application registered in the authentication system.
/// Applications provide SSO support and scope isolation for roles/permissions.
/// </summary>
public class Application : AggregateRoot
{
    /// <summary>
    /// Gets the unique application code (e.g., "CRM", "ERP").
    /// </summary>
    public string Code { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the display name of the application.
    /// </summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the description of the application.
    /// </summary>
    public string? Description { get; private set; }

    /// <summary>
    /// Gets the base URL where the application is hosted.
    /// </summary>
    public string? BaseUrl { get; private set; }

    /// <summary>
    /// Gets the URL of the application logo.
    /// </summary>
    public string? LogoUrl { get; private set; }

    /// <summary>
    /// Gets the URL of the dark-mode logo, or null when the application has
    /// one logo for both modes (clients fall back to <see cref="LogoUrl"/>).
    /// </summary>
    public string? LogoUrlDark { get; private set; }

    /// <summary>
    /// Gets the icon the browser tab shows on the pages this application sends people to, or null
    /// when it has none of its own (the page then shows its logo of the current mode).
    /// </summary>
    public string? FaviconUrl { get; private set; }

    /// <summary>
    /// Gets the address in the application that starts its own sign-in (OpenID Connect Core
    /// 1.0 §4, "Initiating Login from a Third Party"), or null when it has none. Someone who
    /// accepts an invitation carrying one of this application's roles is sent there, with
    /// the issuer appended as <c>iss</c>. Only ever an administrator's registration, never a
    /// request's: that is what keeps the launch from being an open redirect.
    /// </summary>
    public string? InitiateLoginUri { get; private set; }

    /// <summary>
    /// Gets the address this server posts a logout token to when one of the application's
    /// sessions ends (OpenID Connect Back-Channel Logout 1.0, <c>backchannel_logout_uri</c>;
    /// OI-155 PR B2), or null when the application is not told. Only ever an administrator's
    /// registration; the connection is checked again when it is made.
    /// </summary>
    public string? BackchannelLogoutUri { get; private set; }

    /// <summary>
    /// Gets the address of the protected resource this application is the client of (RFC 8707
    /// resource indicator, OI-293 P1), or null when it has none. An MCP server publishes this
    /// address as its resource (RFC 9728), and a host names it in <c>resource</c> when it signs
    /// in. When set, sign-in is accepted only for exactly this address
    /// (<see cref="AdmitsAuthorizeResource"/>, <see cref="AdmitsTokenResource"/>). Only ever an
    /// administrator's registration, unique among applications.
    /// </summary>
    public string? ResourceUri { get; private set; }

    /// <summary>
    /// Gets the contact email for the application.
    /// </summary>
    public string? ContactEmail { get; private set; }

    /// <summary>
    /// Gets whether the application is switched on. This is the stronger of the
    /// two access switches and beats everything: a deactivated application
    /// admits nobody — not invited users, not organization members, not
    /// platform administrators — and no token issued for it can be refreshed.
    /// <see cref="AccessMode"/> is only consulted once this is true.
    /// </summary>
    public bool IsActive { get; private set; }

    /// <summary>
    /// Gets who may sign in while the application is active. Independent of
    /// <see cref="IsActive"/>: this decides the audience, that decides whether
    /// there is an audience at all. New applications start
    /// <see cref="ApplicationAccessMode.Restricted"/>.
    /// </summary>
    public ApplicationAccessMode AccessMode { get; private set; }

    /// <summary>
    /// Stored, never enforced. No registration path reads this value, and none
    /// can: sign-up carries no application identity, and adding one would not
    /// help, since the caller would be the party naming the application. Whether
    /// strangers may create accounts is a property of this server and lives in
    /// <c>Registration:AllowSelfRegistration</c>, applied in
    /// <c>CompleteRegistrationCommandHandler</c> and <c>ExternalLoginCommandHandler</c>.
    /// <para>
    /// Kept for the same reason as <see cref="MaxConcurrentSessions"/>: the
    /// column and the API contract are older than that finding, and removing
    /// them would be a breaking change buying nothing. The console no longer
    /// offers it as a control, which is what mattered — it was showing operators
    /// a switch that switched nothing.
    /// </para>
    /// </summary>
    public bool AllowSelfRegistration { get; private set; }

    /// <summary>
    /// Gets whether the application requires two-step verification (S23). The administrator's
    /// choice, off by default: when on, the identity provider applies it at the authorize
    /// endpoint, at the code exchange and at every refresh of this application's tokens. A
    /// session that did not prove a first factor and an authenticator-app or recovery code
    /// is sent to sign in again, or to set up an authenticator first, and its refresh is
    /// refused. While <c>IdentityProvider:ApplicationMfaEnforcement</c> is <c>Monitor</c>
    /// the server only logs who would be stopped. A change raises
    /// <see cref="ApplicationTwoFactorRequirementChangedEvent"/>.
    /// </summary>
    public bool RequireTwoFactor { get; private set; }

    /// <summary>
    /// Whether this application admits a session that proved <paramref name="methods"/>: it
    /// does not require two steps, or the session proved two factors (S23, AM5 and AM6).
    /// Nothing recorded (<see cref="AuthenticationMethods.Unknown"/>) proves nothing, and an
    /// emailed code is never a second factor.
    /// </summary>
    public bool AdmitsSessionThatProved(AuthenticationMethods methods) =>
        !RequireTwoFactor || methods.IsMfaSatisfied;

    /// <summary>
    /// Gets whether the application requires email verification before login.
    /// </summary>
    public bool RequireEmailVerification { get; private set; }

    /// <summary>
    /// Gets the session timeout in minutes.
    /// </summary>
    public int SessionTimeoutMinutes { get; private set; }

    /// <summary>
    /// Stored, never enforced. No sign-in path reads this value: sessions are
    /// capped per user across the whole platform by
    /// <c>Session:MaxConcurrentSessions</c>, applied in
    /// <c>LoginResponseBuilder.BuildAsync</c>. Counting per application would
    /// also be close to meaningless today — only the OAuth token endpoint sets
    /// <see cref="UserSession.ApplicationId"/>, so every other sign-in leaves it
    /// null and would fall outside any per-application count.
    /// <para>
    /// Kept because the column, the API contract and any integration reading
    /// them are older than that decision; removing it would be a breaking change
    /// buying nothing. The console no longer offers it as a control, which is
    /// what actually mattered: it was showing operators a limit that did not
    /// exist.
    /// </para>
    /// </summary>
    public int MaxConcurrentSessions { get; private set; }

    /// <summary>
    /// Step-up authentication: when set, an authorization request for this app
    /// requires the user to have signed in within this many minutes; an older
    /// SSO session is not accepted and the user must re-authenticate. Null (the
    /// default) disables step-up — the SSO session is honored for its full life.
    /// </summary>
    public int? ReauthenticationMaxAgeMinutes { get; private set; }

    /// <summary>
    /// Whether this application may be opened to delegated access (OI-293, OAuth token
    /// exchange): not while it demands a recent sign-in (<see cref="ReauthenticationMaxAgeMinutes"/>),
    /// because a delegated token never proves how recently the person signed in (owner decision
    /// Q6 (a)). Closing is never refused; a window set later closes nothing, and the grant
    /// refuses such an application for as long as the window is set.
    /// </summary>
    public ErrorOr<Success> EnsureCanBeOpenedToDelegation() =>
        ReauthenticationMaxAgeMinutes is null
            ? Result.Success
            : ApplicationErrors.DelegationBlockedByReauthenticationWindow;

    /// <summary>
    /// Gets the OAuth scopes this application may be granted. An authorize
    /// request is granted the scopes it asks for that are in this set, plus
    /// <c>openid</c>, which every application has; a requested scope outside it
    /// is dropped, not refused. Nobody configured means <c>openid</c> only.
    /// </summary>
    public ScopeSet AllowedScopes { get; private set; } = ScopeSet.OpenIdOnly;

    /// <summary>
    /// Gets whether this application may ask the identity provider to create
    /// the signed-in user's organization (authorize with
    /// <c>create_organization=true</c>). Off by default; a platform
    /// administrator switches it on, naming <see cref="OrganizationCreatorRoleId"/>.
    /// </summary>
    public bool AllowOrganizationCreation { get; private set; }

    /// <summary>
    /// Gets the role of this application granted to the user, inside the
    /// organization, when the organization-creation step completes. Checked
    /// when an administrator saves it and again every time it is used; it is
    /// not a foreign key, so a deleted role makes creation unavailable rather
    /// than blocking the delete.
    /// </summary>
    public Guid? OrganizationCreatorRoleId { get; private set; }

    /// <summary>
    /// Gets the role of this application every person receives once, scoped to it, when they
    /// enter it while it is open to everyone (OI-293 P3), or null for none (the default). Like
    /// <see cref="OrganizationCreatorRoleId"/> it is not a foreign key: checked when an
    /// administrator saves it and again at every entry, so a role deleted, deactivated or emptied
    /// afterwards is given to nobody.
    /// </summary>
    public Guid? DefaultMemberRoleId { get; private set; }

    /// <summary>
    /// Gets the role a person entering this application now is to receive, or null when there is
    /// none to give: no default role is named, or the application admits its invited users only
    /// (the role is given only while it is open to everyone). Whether the person already received
    /// it, and whether the role is usable now, are checked by the caller, which can read both.
    /// </summary>
    public Guid? DefaultMemberRoleForEntry =>
        AccessMode == ApplicationAccessMode.Everyone ? DefaultMemberRoleId : null;

    /// <summary>
    /// Gets whether this application's own server may obtain, with its machine key and no user,
    /// the machine scope <see cref="Constants.MachineClients.Scopes.OrganizationsReadAll"/>: reading
    /// the directory of every organization that enabled the application (OI-202). On by default
    /// (owner decision D-202-2): a platform administrator switches it off per application. Read
    /// again at every directory read, so switching it off takes effect at the next call.
    /// </summary>
    public bool AllowMachineOrganizationsRead { get; private set; } = true;

    /// <summary>
    /// Gets the application's own appearance, the same choices as the platform's
    /// (<see cref="PlatformSettings.Theme"/>), or null when none was ever saved. Kept while
    /// <see cref="ThemeEnabled"/> is off, so switching it on again brings it back.
    /// </summary>
    public PlatformTheme? Theme { get; private set; }

    /// <summary>
    /// Gets which choices of <see cref="Theme"/> are the application's own; the rest are the
    /// platform's, and <see cref="Theme"/> holds for them the values seen at the last save, shown
    /// only while the platform's are not known. Null: saved before the list existed, so every
    /// choice is its own.
    /// </summary>
    public ThemeOwnChoices? ThemeOwnChoices { get; private set; }

    /// <summary>
    /// Gets whether <see cref="Theme"/> replaces the platform's appearance on the accounts pages
    /// this application sends people to. Never true without a <see cref="Theme"/>.
    /// </summary>
    public bool ThemeEnabled { get; private set; }

    /// <summary>
    /// Gets the appearance a visitor sent by this application sees instead of the platform's:
    /// <see cref="Theme"/> while it is switched on, otherwise null (the platform's shows). The
    /// page puts the platform's in place of each choice that <see cref="ThemeOwnChoices"/> does
    /// not name; the server never mixes the two.
    /// </summary>
    public PlatformTheme? EffectiveTheme => ThemeEnabled ? Theme : null;

    /// <summary>
    /// Gets the height the application's logo is shown at on its sign-in pages, or null while
    /// none is chosen (<see cref="Constants.LogoHeights.ApplicationDefaultPx"/> applies). Light
    /// and dark logos share it.
    /// </summary>
    public LogoHeight? LogoHeight { get; private set; }

    /// <summary>
    /// Gets whether the pages this application sends people to have the panel beside the sign-in
    /// form. True by default. While false they have none, whatever design is active: neither the
    /// application's own nor the platform's shows. The designs themselves are not touched.
    /// </summary>
    public bool LoginPanelShown { get; private set; } = true;

    /// <summary>
    /// Gets whether the platform's logo stands in the corner of those pages while they have no
    /// panel. True by default. It means nothing while <see cref="LoginPanelShown"/> is true: the
    /// design in the panel then makes that choice (<see cref="LoginDesign.ShowPlatformLogo"/>).
    /// </summary>
    public bool LoginPlatformLogoShown { get; private set; } = true;

    /// <summary>
    /// Gets the machine scopes, of <see cref="Constants.MachineClients.Scopes.ConsentOnly"/>, this
    /// application's administrator consented to: the ones its machine key may be granted when it
    /// asks for them.
    /// </summary>
    public IReadOnlyList<string> ConsentedMachineScopes =>
        AllowMachineOrganizationsRead ? [Constants.MachineClients.Scopes.OrganizationsReadAll] : [];

    /// <summary>
    /// Gets whether this application's own settings allow the organization
    /// creation step: switched on, allowed, a creator role named, and open to
    /// everyone. An application admitting invited users only cannot be enabled
    /// for an organization at all, and its new users would be refused before
    /// the step. The creator role's own facts are checked by the caller.
    /// </summary>
    public bool OffersOrganizationCreation =>
        IsActive
        && AllowOrganizationCreation
        && OrganizationCreatorRoleId is not null
        && AccessMode != ApplicationAccessMode.Restricted;

    /// <summary>
    /// Gets whether the application has been soft-deleted. Deleted applications
    /// are excluded from operational queries and their credentials are rejected.
    /// </summary>
    public bool IsDeleted { get; private set; }

    /// <summary>
    /// Gets when the application was soft-deleted.
    /// </summary>
    public DateTime? DeletedAt { get; private set; }

    /// <summary>
    /// Gets the user who soft-deleted the application.
    /// </summary>
    public Guid? DeletedBy { get; private set; }

    private readonly List<string> _redirectUris = [];

    /// <summary>
    /// Gets the exact-match allowlist of OAuth redirect URIs for the
    /// authorization-code flow. The authorize endpoint only ever redirects to
    /// one of these values.
    /// </summary>
    public IReadOnlyList<string> RedirectUris => _redirectUris.AsReadOnly();

    private readonly List<string> _postLogoutRedirectUris = [];

    /// <summary>
    /// Gets the exact-match allowlist of addresses the end-session endpoint may
    /// send the browser back to after an RP-initiated logout
    /// (<c>post_logout_redirect_uri</c>). Kept apart from
    /// <see cref="RedirectUris"/>: returning after sign-in and returning after
    /// sign-out are different permissions, granted one by one.
    /// </summary>
    public IReadOnlyList<string> PostLogoutRedirectUris => _postLogoutRedirectUris.AsReadOnly();

    private readonly List<string> _confidentialRedirectUris = [];

    /// <summary>
    /// Gets the exact-match allowlist of the application's server-side redirect URIs (OI-171):
    /// the callbacks of a server that keeps the tokens itself (a Backend-for-Frontend). A code
    /// issued to one of these is redeemable only by a request that authenticates the application
    /// with its sign-in key, and its refresh tokens are bound to that key. Same application, same
    /// <c>client_id</c>, as <see cref="RedirectUris"/>, the public list; an address is in one
    /// list or the other, never both.
    /// </summary>
    public IReadOnlyList<string> ConfidentialRedirectUris => _confidentialRedirectUris.AsReadOnly();

    /// <summary>
    /// Gets whether a person can sign in to the application in a browser: it registered at
    /// least one redirect URI, public or server-side (OI-171). A machine client has none.
    /// </summary>
    /// <remarks>
    /// The list read of <c>IApplicationAccessRepository.GetApplicationsForUserAsync</c> states the
    /// same rule in SQL (an <c>EXISTS</c> over both allowlist tables); change them together.
    /// </remarks>
    public bool HasBrowserSignIn => _redirectUris.Count > 0 || _confidentialRedirectUris.Count > 0;

    private Application() : base()
    {
    }

    public Application(
        Guid id,
        string code,
        string name,
        string? description,
        string? baseUrl,
        string? logoUrl,
        string? contactEmail,
        bool isActive,
        bool allowSelfRegistration,
        bool requireTwoFactor,
        bool requireEmailVerification,
        int sessionTimeoutMinutes,
        int maxConcurrentSessions,
        DateTime createdAt,
        Guid createdBy,
        DateTime? modifiedAt,
        Guid? modifiedBy,
        ApplicationAccessMode accessMode) : base(id)
    {
        Code = code;
        Name = name;
        Description = description;
        BaseUrl = baseUrl;
        LogoUrl = logoUrl;
        ContactEmail = contactEmail;
        IsActive = isActive;
        AccessMode = accessMode;
        AllowSelfRegistration = allowSelfRegistration;
        RequireTwoFactor = requireTwoFactor;
        RequireEmailVerification = requireEmailVerification;
        SessionTimeoutMinutes = sessionTimeoutMinutes;
        MaxConcurrentSessions = maxConcurrentSessions;
        CreatedAt = createdAt;
        CreatedBy = createdBy;
        ModifiedAt = modifiedAt;
        ModifiedBy = modifiedBy;
    }

    /// <summary>
    /// Creates a registration. The application is switched on immediately but
    /// starts <see cref="ApplicationAccessMode.Restricted"/>: nobody can sign in
    /// until an administrator invites them, or opens the application to everyone.
    /// Born-open was the previous behavior and is the defect this default fixes.
    /// </summary>
    public static Application Create(
        string code,
        string name,
        string? description,
        string? baseUrl,
        Guid createdBy)
    {
        var application = new Application
        {
            Code = code.ToUpperInvariant(),
            Name = name,
            Description = description,
            BaseUrl = baseUrl,
            IsActive = true,
            AccessMode = ApplicationAccessMode.Restricted,
            AllowSelfRegistration = false,
            RequireTwoFactor = false,
            RequireEmailVerification = false,
            SessionTimeoutMinutes = 60,
            MaxConcurrentSessions = 5
        };
        application.SetCreated(createdBy);
        return application;
    }

    /// <summary>
    /// Updates the editable settings. Deliberately does NOT touch
    /// <see cref="IsActive"/> — switching an application off is its own command
    /// (<see cref="Activate"/> / <see cref="Deactivate"/>) so a full-object PUT
    /// built from stale client state can never silently switch one back on.
    /// </summary>
    public void Update(
        string name,
        string? description,
        string? baseUrl,
        string? logoUrl,
        string? logoUrlDark,
        string? contactEmail,
        bool allowSelfRegistration,
        bool requireTwoFactor,
        bool requireEmailVerification,
        int sessionTimeoutMinutes,
        int maxConcurrentSessions,
        ApplicationAccessMode accessMode,
        Guid modifiedBy,
        int? reauthenticationMaxAgeMinutes = null)
    {
        Name = name;
        Description = description;
        BaseUrl = baseUrl;
        LogoUrl = logoUrl;
        LogoUrlDark = logoUrlDark;
        ContactEmail = contactEmail;
        var previousAccessMode = AccessMode;
        AccessMode = accessMode;
        AllowSelfRegistration = allowSelfRegistration;
        var twoFactorRequirementChanged = RequireTwoFactor != requireTwoFactor;
        RequireTwoFactor = requireTwoFactor;
        RequireEmailVerification = requireEmailVerification;
        SessionTimeoutMinutes = sessionTimeoutMinutes;
        MaxConcurrentSessions = maxConcurrentSessions;
        ReauthenticationMaxAgeMinutes = reauthenticationMaxAgeMinutes;
        SetModified(modifiedBy);

        // Who may sign in depends on it, so a change is recorded on its own (S23, AM11).
        // Only a change: a save that resends the value it read records nothing.
        if (twoFactorRequirementChanged)
        {
            RaiseDomainEvent(new ApplicationTwoFactorRequirementChangedEvent(
                Guid.NewGuid(),
                Id,
                Code,
                RequireTwoFactor,
                modifiedBy,
                new DateTimeOffset(ModifiedAt!.Value, TimeSpan.Zero)));
        }

        // Opening an application starts handing out its default role for members (OI-293 P3)
        // and lets anyone create an organization through it, so who opened or closed it, and
        // when, is recorded on its own (review F1). Only a change, as above.
        if (previousAccessMode != AccessMode)
        {
            RaiseDomainEvent(new ApplicationAccessModeChangedEvent(
                Guid.NewGuid(),
                Id,
                Code,
                previousAccessMode,
                AccessMode,
                modifiedBy,
                new DateTimeOffset(ModifiedAt!.Value, TimeSpan.Zero)));
        }
    }

    /// <summary>
    /// Hydrates the step-up max-age from persistence without touching audit
    /// fields. For repository use only.
    /// </summary>
    public void LoadReauthenticationMaxAge(int? minutes)
    {
        ReauthenticationMaxAgeMinutes = minutes;
    }

    /// <summary>
    /// Hydrates the dark-mode logo without touching audit fields. For
    /// repository use only.
    /// </summary>
    public void LoadLogoUrlDark(string? logoUrlDark)
    {
        LogoUrlDark = logoUrlDark;
    }

    /// <summary>
    /// Hydrates the tab icon without touching audit fields. For repository use only.
    /// </summary>
    public void LoadFaviconUrl(string? faviconUrl)
    {
        FaviconUrl = faviconUrl;
    }

    /// <summary>
    /// Sets or clears the tab icon. Null and blank both mean none.
    /// </summary>
    public void SetFaviconUrl(string? faviconUrl, Guid modifiedBy)
    {
        FaviconUrl = string.IsNullOrWhiteSpace(faviconUrl) ? null : faviconUrl;
        SetModified(modifiedBy);
    }

    /// <summary>
    /// Hydrates the initiate-login URI without touching audit fields. For repository use
    /// only.
    /// </summary>
    public void LoadInitiateLoginUri(string? initiateLoginUri)
    {
        InitiateLoginUri = initiateLoginUri;
    }

    /// <summary>
    /// Replaces the initiate-login URI; blank removes it. Its format (an absolute https
    /// address, http on a loopback host only, no fragment, no user information) is enforced
    /// by command validation, as for <see cref="SetRedirectUris"/>.
    /// </summary>
    public void SetInitiateLoginUri(string? initiateLoginUri, Guid modifiedBy)
    {
        InitiateLoginUri = string.IsNullOrWhiteSpace(initiateLoginUri) ? null : initiateLoginUri.Trim();
        SetModified(modifiedBy);
    }

    /// <summary>
    /// Hydrates the back-channel logout address without touching audit fields. For repository
    /// use only.
    /// </summary>
    public void LoadBackchannelLogoutUri(string? backchannelLogoutUri)
    {
        BackchannelLogoutUri = backchannelLogoutUri;
    }

    /// <summary>
    /// Replaces the back-channel logout address; blank removes it, and the application is told
    /// nothing more. Its format (an absolute https address, http on a loopback host only, no
    /// fragment, no user information, printable ASCII, at most 500 characters) is enforced by
    /// command validation, as for <see cref="SetInitiateLoginUri"/>.
    /// </summary>
    public void SetBackchannelLogoutUri(string? backchannelLogoutUri, Guid modifiedBy)
    {
        BackchannelLogoutUri = string.IsNullOrWhiteSpace(backchannelLogoutUri) ? null : backchannelLogoutUri.Trim();
        SetModified(modifiedBy);
    }

    /// <summary>
    /// Hydrates the resource address without touching audit fields. For repository use only.
    /// </summary>
    public void LoadResourceUri(string? resourceUri)
    {
        ResourceUri = resourceUri;
    }

    /// <summary>
    /// Replaces the resource address (OI-293 P1); blank removes it, and the <c>resource</c>
    /// parameter is ignored again. Its format (an absolute https address, http on a loopback host
    /// only, no fragment, no user information, printable ASCII, at most 500 characters) is
    /// enforced by command validation, and its uniqueness by the command handler and an index,
    /// as for <see cref="SetBackchannelLogoutUri"/>.
    /// </summary>
    public void SetResourceUri(string? resourceUri, Guid modifiedBy)
    {
        ResourceUri = string.IsNullOrWhiteSpace(resourceUri) ? null : resourceUri.Trim();
        SetModified(modifiedBy);
    }

    /// <summary>
    /// Whether an authorize request naming <paramref name="resource"/> may go on (RFC 8707 §2).
    /// Without a resource address, always: the parameter is ignored, as before it existed. With
    /// one, the request must name exactly that address, once: absent, repeated or different is
    /// refused, and so is a trailing slash or another letter case (ordinal, no normalisation).
    /// </summary>
    /// <param name="resource">The <c>resource</c> parameter, or null when absent.</param>
    /// <param name="repeated">Whether the request carried the parameter more than once.</param>
    public bool AdmitsAuthorizeResource(string? resource, bool repeated) =>
        ResourceUri is null || (!repeated && NamesResource(resource));

    /// <summary>
    /// Whether a token request (the code or refresh grant) naming <paramref name="resource"/> may
    /// go on. As <see cref="AdmitsAuthorizeResource"/>, except that an absent parameter is
    /// accepted: the code and the refresh token are already bound to this application, which has
    /// one address, so requiring the parameter again would protect nothing.
    /// </summary>
    /// <param name="resource">The <c>resource</c> parameter, or null when absent.</param>
    /// <param name="repeated">Whether the request carried the parameter more than once.</param>
    public bool AdmitsTokenResource(string? resource, bool repeated) =>
        ResourceUri is null || (!repeated && (resource is null || NamesResource(resource)));

    private bool NamesResource(string? resource) =>
        string.Equals(resource, ResourceUri, StringComparison.Ordinal);

    /// <summary>
    /// Hydrates the allowed scopes from their stored text without touching audit
    /// fields. NULL (every row written before scopes existed) is <c>openid</c>
    /// only. For repository use only.
    /// </summary>
    public void LoadAllowedScopes(string? stored)
    {
        AllowedScopes = ScopeSet.FromStored(stored);
    }

    /// <summary>
    /// Replaces the allowed scopes with the ones an administrator chose.
    /// <c>openid</c> may be named and changes nothing; an empty list leaves
    /// <c>openid</c> only.
    /// </summary>
    /// <returns>
    /// <c>Application.AllowedScopesInvalid</c>, and no change, when a name is not
    /// a scope this server grants.
    /// </returns>
    public ErrorOr<Success> SetAllowedScopes(IEnumerable<string?> scopes, Guid modifiedBy)
    {
        var allowed = ScopeSet.FromNames(scopes);
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        AllowedScopes = allowed.Value;
        SetModified(modifiedBy);
        return Result.Success;
    }

    /// <summary>
    /// Hydrates the organization-creation settings without touching audit
    /// fields. For repository use only.
    /// </summary>
    public void LoadOrganizationCreation(bool allow, Guid? creatorRoleId)
    {
        AllowOrganizationCreation = allow;
        OrganizationCreatorRoleId = creatorRoleId;
    }

    /// <summary>
    /// Replaces the organization-creation settings. Allowing creation requires
    /// a creator role; whether that role is usable (this application's, active,
    /// carrying permissions the saving administrator holds) is checked by the
    /// caller, which can read roles.
    /// </summary>
    /// <returns>
    /// <c>Application.OrganizationCreatorRoleInvalid</c>, and no change, when
    /// creation is allowed without a role.
    /// </returns>
    public ErrorOr<Success> SetOrganizationCreation(bool allow, Guid? creatorRoleId, Guid modifiedBy)
    {
        var roleId = creatorRoleId == Guid.Empty ? null : creatorRoleId;
        if (allow && roleId is null)
        {
            return ApplicationErrors.OrganizationCreatorRoleInvalid;
        }

        AllowOrganizationCreation = allow;
        OrganizationCreatorRoleId = roleId;
        SetModified(modifiedBy);
        return Result.Success;
    }

    /// <summary>
    /// Hydrates the default role for new members without touching audit fields. For repository
    /// use only.
    /// </summary>
    public void LoadDefaultMemberRole(Guid? roleId)
    {
        DefaultMemberRoleId = roleId;
    }

    /// <summary>
    /// Names the default role for new members, or clears it with null or <see cref="Guid.Empty"/>.
    /// Whether the role is usable (this application's, active, carrying permissions the saving
    /// administrator holds) is checked by the caller, which can read roles. A change raises
    /// <see cref="ApplicationDefaultMemberRoleChangedEvent"/>; saving the value it already has
    /// changes and records nothing.
    /// </summary>
    public void SetDefaultMemberRole(Guid? roleId, Guid modifiedBy)
    {
        var role = roleId == Guid.Empty ? null : roleId;
        if (role == DefaultMemberRoleId)
        {
            return;
        }

        var previous = DefaultMemberRoleId;
        DefaultMemberRoleId = role;
        SetModified(modifiedBy);

        RaiseDomainEvent(new ApplicationDefaultMemberRoleChangedEvent(
            Guid.NewGuid(),
            Id,
            Code,
            previous,
            role,
            modifiedBy,
            new DateTimeOffset(ModifiedAt!.Value, TimeSpan.Zero)));
    }

    /// <summary>
    /// Hydrates the machine directory consent without touching audit fields. For repository use
    /// only.
    /// </summary>
    public void LoadMachineOrganizationsRead(bool allow)
    {
        AllowMachineOrganizationsRead = allow;
    }

    /// <summary>
    /// Switches the machine directory consent (<see cref="AllowMachineOrganizationsRead"/>).
    /// </summary>
    /// <returns>False, and no change, when the consent already has that value.</returns>
    public bool SetMachineOrganizationsRead(bool allow, Guid modifiedBy)
    {
        if (AllowMachineOrganizationsRead == allow)
        {
            return false;
        }

        AllowMachineOrganizationsRead = allow;
        SetModified(modifiedBy);
        return true;
    }

    /// <summary>
    /// Hydrates the application's own appearance without touching audit fields. A stored switch
    /// with no readable appearance beside it reads as off: the platform's appearance shows. For
    /// repository use only.
    /// </summary>
    public void LoadAppearance(PlatformTheme? theme, ThemeOwnChoices? own, bool enabled)
    {
        Theme = theme;
        ThemeOwnChoices = theme is null ? null : own;
        ThemeEnabled = enabled && theme is not null;
    }

    /// <summary>
    /// Switches the application's own appearance on or off and, when <paramref name="theme"/> is
    /// given, replaces it with its list of own choices; null keeps both as saved, so switching
    /// off never loses them. A theme given without a list makes every choice the application's
    /// own, as a console from before the list means it. The theme arrives validated:
    /// <see cref="PlatformTheme"/> exists only through <see cref="PlatformTheme.Create"/>.
    /// </summary>
    /// <returns>
    /// True when anything changed; false, and no change, when the switch and the appearance were
    /// already these. <c>Application.AppearanceThemeRequired</c>, and no change, when it is
    /// switched on with no appearance sent or saved.
    /// </returns>
    public ErrorOr<bool> SetAppearance(bool enabled, PlatformTheme? theme, ThemeOwnChoices? own, Guid modifiedBy)
    {
        var nextTheme = theme ?? Theme;
        var nextOwn = theme is null ? ThemeOwnChoices : own ?? ThemeOwnChoices.Every;
        if (enabled && nextTheme is null)
        {
            return ApplicationErrors.AppearanceThemeRequired;
        }

        // No list and the list of every choice say the same today: going from one to the other
        // alone is not a change.
        if (ThemeEnabled == enabled
            && Equals(Theme, nextTheme)
            && Equals(ThemeOwnChoices ?? ThemeOwnChoices.Every, nextOwn ?? ThemeOwnChoices.Every))
        {
            return false;
        }

        Theme = nextTheme;
        ThemeOwnChoices = nextOwn;
        ThemeEnabled = enabled;
        SetModified(modifiedBy);
        return true;
    }

    /// <summary>
    /// Hydrates the logo's height on the sign-in pages without touching audit fields. For
    /// repository use only.
    /// </summary>
    public void LoadLogoHeight(int? px)
    {
        LogoHeight = LogoHeight.FromStored(px);
    }

    /// <summary>
    /// Sets the logo's height on the sign-in pages (null: back to the default). Saved on its own,
    /// never by <c>Update</c>, for the reason given at <see cref="SetAppearance"/>'s command: the
    /// console's update is a full-object save built from a possibly stale copy.
    /// </summary>
    /// <returns>False, and no change, when the height was already this.</returns>
    public bool SetLogoHeight(LogoHeight? logoHeight, Guid modifiedBy)
    {
        if (Equals(LogoHeight, logoHeight))
        {
            return false;
        }

        LogoHeight = logoHeight;
        SetModified(modifiedBy);
        return true;
    }

    /// <summary>
    /// Hydrates the panel of the application's sign-in pages without touching audit fields. For
    /// repository use only.
    /// </summary>
    public void LoadLoginPanel(bool shown, bool platformLogoShown)
    {
        LoginPanelShown = shown;
        LoginPlatformLogoShown = platformLogoShown;
    }

    /// <summary>
    /// Shows or hides the panel of the application's sign-in pages, and chooses whether the
    /// platform's logo stands on them while it is hidden. That choice is kept while the panel is
    /// shown. Null leaves a value as it is. Saved on its own, never by <c>Update</c>, for the
    /// reason given at <see cref="SetLogoHeight"/>.
    /// </summary>
    /// <returns>False, and no change, when both were already these.</returns>
    public bool SetLoginPanel(bool? shown, bool? platformLogoShown, Guid modifiedBy)
    {
        var newShown = shown ?? LoginPanelShown;
        var newPlatformLogoShown = platformLogoShown ?? LoginPlatformLogoShown;
        if (LoginPanelShown == newShown && LoginPlatformLogoShown == newPlatformLogoShown)
        {
            return false;
        }

        LoginPanelShown = newShown;
        LoginPlatformLogoShown = newPlatformLogoShown;
        SetModified(modifiedBy);
        return true;
    }

    /// <summary>
    /// Hydrates the redirect URI allowlist from persistence without touching
    /// audit fields. For repository use only.
    /// </summary>
    public void LoadRedirectUris(IEnumerable<string> uris)
    {
        _redirectUris.Clear();
        _redirectUris.AddRange(NormalizeRedirectUris(uris));
    }

    /// <summary>
    /// Replaces the redirect URI allowlist (trimmed, de-duplicated).
    /// URI format rules are enforced by command validation; the entity only
    /// guarantees a clean, duplicate-free list.
    /// </summary>
    public void SetRedirectUris(IEnumerable<string> uris, Guid modifiedBy)
    {
        _redirectUris.Clear();
        _redirectUris.AddRange(NormalizeRedirectUris(uris));
        SetModified(modifiedBy);
    }

    /// <summary>
    /// Checks whether the given redirect URI is on the allowlist. Comparison is
    /// exact (ordinal) per OAuth 2.0 security best practice — no wildcard or
    /// prefix matching, ever.
    /// </summary>
    public bool IsRedirectUriAllowed(string redirectUri)
    {
        return _redirectUris.Contains(redirectUri, StringComparer.Ordinal);
    }

    /// <summary>
    /// Hydrates the post-logout redirect URI allowlist from persistence without
    /// touching audit fields. For repository use only.
    /// </summary>
    public void LoadPostLogoutRedirectUris(IEnumerable<string> uris)
    {
        _postLogoutRedirectUris.Clear();
        _postLogoutRedirectUris.AddRange(NormalizeRedirectUris(uris));
    }

    /// <summary>
    /// Replaces the post-logout redirect URI allowlist (trimmed, de-duplicated).
    /// URI format rules are enforced by command validation, as for
    /// <see cref="SetRedirectUris"/>.
    /// </summary>
    public void SetPostLogoutRedirectUris(IEnumerable<string> uris, Guid modifiedBy)
    {
        _postLogoutRedirectUris.Clear();
        _postLogoutRedirectUris.AddRange(NormalizeRedirectUris(uris));
        SetModified(modifiedBy);
    }

    /// <summary>
    /// Checks whether the browser may be sent back to the given address after
    /// signing out. Exact (ordinal) comparison, as for sign-in: a differing case,
    /// a trailing slash or an extra query parameter is a different address, and
    /// anything else would turn the end-session endpoint into an open redirect.
    /// </summary>
    public bool IsPostLogoutRedirectUriAllowed(string postLogoutRedirectUri)
    {
        return _postLogoutRedirectUris.Contains(postLogoutRedirectUri, StringComparer.Ordinal);
    }

    /// <summary>
    /// Hydrates the server-side redirect URI allowlist from persistence without touching audit
    /// fields. For repository use only.
    /// </summary>
    public void LoadConfidentialRedirectUris(IEnumerable<string> uris)
    {
        _confidentialRedirectUris.Clear();
        _confidentialRedirectUris.AddRange(NormalizeRedirectUris(uris));
    }

    /// <summary>
    /// Replaces the server-side redirect URI allowlist (trimmed, de-duplicated). URI format rules
    /// are enforced by command validation, as for <see cref="SetRedirectUris"/>; that no address
    /// is in both lists is checked on the lists as they stand after the update, by
    /// <see cref="EnsureRedirectListsDisjoint"/>.
    /// </summary>
    public void SetConfidentialRedirectUris(IEnumerable<string> uris, Guid modifiedBy)
    {
        _confidentialRedirectUris.Clear();
        _confidentialRedirectUris.AddRange(NormalizeRedirectUris(uris));
        SetModified(modifiedBy);
    }

    /// <summary>
    /// Checks whether the given redirect URI is on the server-side allowlist. Exact (ordinal)
    /// comparison, as for <see cref="IsRedirectUriAllowed"/>.
    /// </summary>
    public bool IsConfidentialRedirectUriAllowed(string redirectUri)
    {
        return _confidentialRedirectUris.Contains(redirectUri, StringComparer.Ordinal);
    }

    /// <summary>
    /// An address in both the public and the server-side list would be ambiguous: the authorize
    /// request could not tell whether its code may be redeemed without the application's key.
    /// Checked on the lists as they stand after an update, so a request that sends one list is
    /// held against the stored other.
    /// </summary>
    /// <returns><c>Application.RedirectUriInBothLists</c> when an address is in both.</returns>
    public ErrorOr<Success> EnsureRedirectListsDisjoint()
    {
        return _redirectUris.Intersect(_confidentialRedirectUris, StringComparer.Ordinal).Any()
            ? ApplicationErrors.RedirectUriInBothLists
            : Result.Success;
    }

    private static IEnumerable<string> NormalizeRedirectUris(IEnumerable<string> uris)
    {
        return uris
            .Select(u => u?.Trim() ?? string.Empty)
            .Where(u => u.Length > 0)
            .Distinct(StringComparer.Ordinal);
    }

    /// <summary>
    /// Switches the application on. Does not change who may sign in — that is
    /// <see cref="AccessMode"/>, which this deliberately leaves alone so an
    /// application reactivated after an incident comes back with the same
    /// audience it had when it was switched off.
    /// </summary>
    public void Activate(Guid modifiedBy)
    {
        IsActive = true;
        SetModified(modifiedBy);
    }

    /// <summary>
    /// Switches the application off for everyone. Callers are expected to also
    /// revoke the application's refresh tokens and terminate its sessions;
    /// already-issued access tokens survive until they expire on their own.
    /// </summary>
    public void Deactivate(Guid modifiedBy)
    {
        IsActive = false;
        SetModified(modifiedBy);
    }

    /// <summary>
    /// Soft-deletes the application: the record is kept for referential
    /// integrity and history, but it is deactivated, excluded from operational
    /// queries, and its credentials stop validating.
    /// </summary>
    public void Delete(Guid deletedBy)
    {
        IsDeleted = true;
        DeletedAt = DateTime.UtcNow;
        DeletedBy = deletedBy;
        IsActive = false;
        SetModified(deletedBy);
    }

    /// <summary>
    /// Hydrates the deletion state from persistence without touching audit
    /// fields. For repository use only.
    /// </summary>
    public void LoadDeletionState(bool isDeleted, DateTime? deletedAt, Guid? deletedBy)
    {
        IsDeleted = isDeleted;
        DeletedAt = deletedAt;
        DeletedBy = deletedBy;
    }
}
