using Auth.Application.Common;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Application.DTOs;
using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Applications.UpdateApplication;

/// <summary>
/// Handler for updating an existing application.
/// </summary>
public class UpdateApplicationCommandHandler : IRequestHandler<UpdateApplicationCommand, ErrorOr<ApplicationDto>>
{
    private readonly IApplicationRepository _applicationRepository;
    private readonly ICredentialRevocationService _credentialRevocation;
    private readonly IAuthorizationCodeRepository _authorizationCodes;
    private readonly IImageUrlComposer _imageUrlComposer;
    private readonly ApplicationRoleUsabilityCheck _roleUsability;
    private readonly PermissionGrantGuard _grantGuard;
    private readonly ImageReferenceGuard _imageReferenceGuard;
    private readonly IPublisher _publisher;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly ILogger<UpdateApplicationCommandHandler> _logger;

    public UpdateApplicationCommandHandler(
        IApplicationRepository applicationRepository,
        ICredentialRevocationService credentialRevocation,
        IAuthorizationCodeRepository authorizationCodes,
        IImageUrlComposer imageUrlComposer,
        ApplicationRoleUsabilityCheck roleUsability,
        PermissionGrantGuard grantGuard,
        ImageReferenceGuard imageReferenceGuard,
        IPublisher publisher,
        IDomainEventDispatcher eventDispatcher,
        ILogger<UpdateApplicationCommandHandler> logger)
    {
        _applicationRepository = applicationRepository;
        _credentialRevocation = credentialRevocation;
        _authorizationCodes = authorizationCodes;
        _imageUrlComposer = imageUrlComposer;
        _roleUsability = roleUsability;
        _grantGuard = grantGuard;
        _imageReferenceGuard = imageReferenceGuard;
        _publisher = publisher;
        _eventDispatcher = eventDispatcher;
        _logger = logger;
    }

    public async Task<ErrorOr<ApplicationDto>> Handle(UpdateApplicationCommand request, CancellationToken cancellationToken)
    {
        var application = await _applicationRepository.GetByIdAsync(request.Id, cancellationToken);

        if (application == null)
        {
            return ApplicationErrors.NotFound(request.Id);
        }

        // An omitted mode or two-step requirement leaves it as it is (S23, AM11): this
        // is a full replacement for every other field, and a body that forgot one of
        // these used to close the application down or switch the requirement off.
        var accessMode = request.AccessMode ?? application.AccessMode;
        var requireTwoFactor = request.RequireTwoFactor ?? application.RequireTwoFactor;

        // Read the mode BEFORE Update overwrites it: closing an application down
        // to its invitation list is what makes the two checks below necessary,
        // and after the call there is nothing left to compare against.
        var wasOpenToEveryone = application.AccessMode == ApplicationAccessMode.Everyone;
        var closingDown = wasOpenToEveryone && accessMode == ApplicationAccessMode.Restricted;

        if (closingDown)
        {
            // A restricted application admits only the users on its own access
            // list, so it cannot have enabled organizations. Refused rather than
            // disabling them silently: several companies losing access deserves
            // a deliberate act, recorded per organization, not a side effect of
            // changing a dropdown.
            if (await _applicationRepository.HasActiveOrganizationsAsync(request.Id, cancellationToken))
            {
                _logger.LogWarning(
                    "Refused to restrict application {ApplicationId} ({ApplicationCode}): organizations still have it enabled",
                    application.Id, application.Code);

                return ApplicationErrors.CannotRestrictWithActiveOrganizations;
            }
        }

        // Read before Update overwrites it: an unchanged logo needs no claim.
        var storedLogoUrl = application.LogoUrl;
        var storedLogoUrlDark = application.LogoUrlDark;
        var storedFaviconUrl = application.FaviconUrl;

        // The dark-mode logo arrived after this contract was published, so a
        // client that does not know it must not strip it: null leaves it as it
        // is, and the empty string removes it.
        var requestedLogoUrlDark = request.LogoUrlDark switch
        {
            null => storedLogoUrlDark,
            "" => null,
            var value => value,
        };

        // The three allowlists as stored, for the audit row of what this save changes in them.
        IReadOnlyList<string> storedRedirectUris = [.. application.RedirectUris];
        IReadOnlyList<string> storedConfidentialRedirectUris = [.. application.ConfidentialRedirectUris];
        IReadOnlyList<string> storedPostLogoutRedirectUris = [.. application.PostLogoutRedirectUris];

        // The two launch addresses as stored, for the audit row of what this save changes in them
        // (OI-192): an accepted invitation sends the invitee to one of them.
        var storedInitiateLoginUri = application.InitiateLoginUri;
        var storedBaseUrl = application.BaseUrl;

        // Where this server posts the application's logout tokens, as stored (OI-155 PR B2), for
        // the audit row of the redirect allowlists: a change sends those tokens elsewhere.
        var storedBackchannelLogoutUri = application.BackchannelLogoutUri;

        // The role a person entering now receives (OI-293 P3), read BEFORE Update overwrites the
        // access mode: opening the application turns a stored default role on.
        var storedDefaultRoleForEntry = application.DefaultMemberRoleForEntry;

        // The resource address as stored (OI-293 P1), for the same audit row: a change decides
        // which sign-ins this application accepts.
        var storedResourceUri = application.ResourceUri;

        // Update application. The client resends the composed absolute URL it
        // last read, so the logo is normalized back to its storage key —
        // otherwise the row stores a host-bound URL that breaks the moment the
        // public image base changes. External URLs pass through untouched.
        application.Update(
            request.Name,
            request.Description,
            request.BaseUrl,
            _imageUrlComposer.Decompose(request.LogoUrl),
            _imageUrlComposer.Decompose(requestedLogoUrlDark),
            request.ContactEmail,
            request.AllowSelfRegistration,
            requireTwoFactor,
            request.RequireEmailVerification,
            request.SessionTimeoutMinutes,
            request.MaxConcurrentSessions,
            accessMode,
            request.ModifiedBy,
            request.ReauthenticationMaxAgeMinutes);

        // Null means "leave the allowlist untouched"; an empty list clears it.
        if (request.RedirectUris is not null)
        {
            application.SetRedirectUris(request.RedirectUris, request.ModifiedBy);
        }

        // The post-logout allowlist follows the same rule: null leaves it as it
        // is, so a client that does not know the field cannot strip it.
        if (request.PostLogoutRedirectUris is not null)
        {
            application.SetPostLogoutRedirectUris(request.PostLogoutRedirectUris, request.ModifiedBy);
        }

        // The server-side allowlist (OI-171), same rule. Then the two sign-in lists are held
        // against each other as they now stand, so a request that sends one list is checked
        // against the stored other: an address in both would leave authorize unable to tell
        // whether its code may be redeemed without the application's key.
        if (request.ConfidentialRedirectUris is not null)
        {
            application.SetConfidentialRedirectUris(request.ConfidentialRedirectUris, request.ModifiedBy);
        }

        var disjoint = application.EnsureRedirectListsDisjoint();
        if (disjoint.IsError)
        {
            return disjoint.Errors;
        }

        // The tab icon (OI-353): null leaves it, the empty string removes it.
        if (request.FaviconUrl is not null)
        {
            application.SetFaviconUrl(_imageUrlComposer.Decompose(request.FaviconUrl), request.ModifiedBy);
        }

        // The initiate-login URI (OI-192) arrived after this contract too, and the console's
        // logo uploads re-send the body without it: null leaves it as it is, and the empty
        // string removes it, as for the dark-mode logo.
        if (request.InitiateLoginUri is not null)
        {
            application.SetInitiateLoginUri(request.InitiateLoginUri, request.ModifiedBy);
        }

        // The same rule for the back-channel logout address (OI-155 PR B2): null leaves it, so an
        // older client cannot strip it; the empty string removes it.
        if (request.BackchannelLogoutUri is not null)
        {
            application.SetBackchannelLogoutUri(request.BackchannelLogoutUri, request.ModifiedBy);
        }

        // The same rule for the resource address (OI-293 P1): null leaves it, the empty string
        // removes it. A new address must be no other application's, deleted ones included; the
        // unique index is this check's backstop. An unchanged one needs no look.
        if (request.ResourceUri is not null)
        {
            application.SetResourceUri(request.ResourceUri, request.ModifiedBy);
            if (application.ResourceUri is { } resourceUri &&
                !string.Equals(resourceUri, storedResourceUri, StringComparison.Ordinal) &&
                await _applicationRepository.IsResourceUriInUseAsync(resourceUri, application.Id, cancellationToken))
            {
                return ApplicationErrors.ResourceUriInUse;
            }
        }

        // Same rule for the allowed scopes: null leaves them as they are, so a
        // client that does not know the field cannot strip them; an empty list
        // clears them to openid only. Narrowing takes effect at each session's
        // next refresh; widening at its next authorize.
        if (request.AllowedScopes is not null)
        {
            var scopes = application.SetAllowedScopes(request.AllowedScopes, request.ModifiedBy);
            if (scopes.IsError)
            {
                return scopes.Errors;
            }
        }

        var organizationCreation = await ApplyOrganizationCreationAsync(application, request, cancellationToken);
        if (organizationCreation.IsError)
        {
            return organizationCreation.Errors;
        }

        var defaultMemberRole = await ApplyDefaultMemberRoleAsync(
            application, request, storedDefaultRoleForEntry, cancellationToken);
        if (defaultMemberRole.IsError)
        {
            return defaultMemberRole.Errors;
        }

        // Last before the write, so a request refused above claims nothing.
        // Each slot is checked against its own stored value: an unchanged slot
        // needs no claim, a new upload key must be the actor's.
        foreach (var (incoming, stored) in new[]
                 {
                     (request.LogoUrl, storedLogoUrl),
                     (requestedLogoUrlDark, storedLogoUrlDark),
                     (application.FaviconUrl, storedFaviconUrl),
                 })
        {
            var logo = await _imageReferenceGuard.EnsureCanStoreAsync(
                incoming, stored, request.ModifiedBy, cancellationToken);
            if (logo.IsError)
            {
                return logo.Errors;
            }
        }

        await _applicationRepository.UpdateAsync(application, cancellationToken);

        // What the application raised while it changed (its two-step requirement), after
        // the save: an audit row never records a change that was not kept.
        await _eventDispatcher.DispatchEventsAsync(application, CancellationToken.None);

        if (closingDown)
        {
            // Everyone who was signed in got there under the open policy, and
            // most of them are no longer entitled. Every session of the
            // application ends now, its refresh tokens with it, and each ended
            // session's id is blacklisted, so the access tokens already out are
            // refused from the next request. Ending the rows without that would
            // also disarm a later switch-off, which finds no open row to
            // blacklist. Not on the request's token: the application is saved.
            await _credentialRevocation.TerminateApplicationSessionsAsync(
                application.Id,
                userId: null,
                request.ModifiedBy,
                TokenRevocationReasons.ApplicationAccessRevoked,
                CancellationToken.None);

            _logger.LogInformation(
                "Application {ApplicationId} ({ApplicationCode}) restricted to invited users; its tokens and sessions were revoked",
                application.Id, application.Code);
        }
        _logger.LogInformation(
            "Application updated: {ApplicationId} ({ApplicationCode}) by {ModifiedBy}",
            application.Id, application.Code, request.ModifiedBy);

        // After the commit, and not cancellable by the client: the lists are saved. The audit
        // handler swallows its own failures, so this never turns a saved update into an error.
        var listsChanged = new ApplicationRedirectUrisChangedEvent(
            Guid.NewGuid(),
            application.Id,
            application.Code,
            RedirectListChange.Between(storedRedirectUris, application.RedirectUris),
            RedirectListChange.Between(storedConfidentialRedirectUris, application.ConfidentialRedirectUris),
            RedirectListChange.Between(storedPostLogoutRedirectUris, application.PostLogoutRedirectUris),
            request.ModifiedBy,
            DateTimeOffset.UtcNow,
            BackchannelLogoutUri: LaunchAddressChange.Between(storedBackchannelLogoutUri, application.BackchannelLogoutUri),
            ResourceUri: LaunchAddressChange.Between(storedResourceUri, application.ResourceUri));
        if (listsChanged.HasChanges)
        {
            await _publisher.Publish(listsChanged, CancellationToken.None);
        }

        // Same for the launch addresses: one row when either changed, none when neither did
        // (a null initiate-login URI on the request leaves it unchanged).
        var launchAddressesChanged = new ApplicationLaunchAddressesChangedEvent(
            Guid.NewGuid(),
            application.Id,
            application.Code,
            LaunchAddressChange.Between(storedInitiateLoginUri, application.InitiateLoginUri),
            LaunchAddressChange.Between(storedBaseUrl, application.BaseUrl),
            request.ModifiedBy,
            DateTimeOffset.UtcNow);
        if (launchAddressesChanged.HasChanges)
        {
            await _publisher.Publish(launchAddressesChanged, CancellationToken.None);
        }

        // The resource address was set for the first time or changed (OI-293, deviation 435
        // option (a)): a sign-in made before it, or under the old one, never named the address the
        // application now requires, and the token endpoint accepts a refresh without `resource`,
        // so those sessions would keep refreshing. Every session of the application ends now,
        // unless the restriction above already ended them all. Clearing the address or saving it
        // unchanged ends nothing. Last, after the audit rows above, so a failure here cannot lose
        // the row that records the change; it answers 500 with the address saved, and clearing the
        // address and setting it again ends the sessions. Not on the request's token: the
        // application is saved.
        if (!closingDown &&
            application.ResourceUri is { } savedResourceUri &&
            !string.Equals(savedResourceUri, storedResourceUri, StringComparison.Ordinal))
        {
            // The sign-in codes not redeemed yet go first (REVIEW 191 F1): one issued without
            // `resource` just before the save would otherwise still redeem in its remaining
            // minute, since the exchange accepts an absent `resource`, and start a session after
            // the sweep below has passed. Redeemed codes stay, so a replay is still recognised.
            var discarded = await _authorizationCodes.DeleteUnredeemedForApplicationAsync(
                application.Id, CancellationToken.None);

            var ended = await _credentialRevocation.TerminateApplicationSessionsAsync(
                application.Id,
                userId: null,
                request.ModifiedBy,
                TokenRevocationReasons.ApplicationResourceChanged,
                CancellationToken.None);

            _logger.LogInformation(
                "Application {ApplicationId} ({ApplicationCode}) resource address changed; {CodeCount} unredeemed sign-in codes discarded, {SessionCount} sessions ended",
                application.Id, application.Code, discarded, ended);
        }

        return new ApplicationDto
        {
            Id = application.Id,
            Code = application.Code,
            Name = application.Name,
            Description = application.Description,
            BaseUrl = application.BaseUrl,
            LogoUrl = _imageUrlComposer.Compose(application.LogoUrl),
            LogoUrlDark = _imageUrlComposer.Compose(application.LogoUrlDark),
            FaviconUrl = _imageUrlComposer.Compose(application.FaviconUrl),
            InitiateLoginUri = application.InitiateLoginUri,
            BackchannelLogoutUri = application.BackchannelLogoutUri,
            ResourceUri = application.ResourceUri,
            ContactEmail = application.ContactEmail,
            IsActive = application.IsActive,
            AccessMode = application.AccessMode,
            AllowSelfRegistration = application.AllowSelfRegistration,
            RequireTwoFactor = application.RequireTwoFactor,
            RequireEmailVerification = application.RequireEmailVerification,
            SessionTimeoutMinutes = application.SessionTimeoutMinutes,
            MaxConcurrentSessions = application.MaxConcurrentSessions,
            ReauthenticationMaxAgeMinutes = application.ReauthenticationMaxAgeMinutes,
            RedirectUris = [.. application.RedirectUris],
            PostLogoutRedirectUris = [.. application.PostLogoutRedirectUris],
            ConfidentialRedirectUris = [.. application.ConfidentialRedirectUris],
            AllowedScopes = [.. application.AllowedScopes.OptionalNames],
            AllowOrganizationCreation = application.AllowOrganizationCreation,
            OrganizationCreatorRoleId = application.OrganizationCreatorRoleId,
            DefaultMemberRoleId = application.DefaultMemberRoleId,
            ThemeEnabled = application.ThemeEnabled,
            Theme = PlatformThemeDto.FromOrNull(application.Theme),
            ThemeOwnChoices = application.ThemeOwnChoices?.Names,
            LogoHeightPx = application.LogoHeight?.Px,
            LoginPanelShown = application.LoginPanelShown,
            LoginPlatformLogoShown = application.LoginPlatformLogoShown,
            CreatedAt = application.CreatedAt,
            CreatedBy = application.CreatedBy,
            ModifiedAt = application.ModifiedAt,
            ModifiedBy = application.ModifiedBy
        };
    }

    /// <summary>
    /// Applies the organization-creation settings. Null leaves each one as it is,
    /// because the logo upload re-sends the whole body without them.
    /// </summary>
    /// <remarks>
    /// Checked only when the effective configuration changes, so renaming an
    /// application that already allows creation does not re-test the
    /// administrator saving the rename. When creation ends up allowed, the role
    /// must be this application's, active and non-empty, and the administrator
    /// must hold every permission it carries: the organization-creation step
    /// grants this role with no guard of its own, so this save is where the
    /// authority for every later grant is checked. No amplification through
    /// configuration, the same rule as assigning the role directly.
    /// </remarks>
    private async Task<ErrorOr<Success>> ApplyOrganizationCreationAsync(
        Auth.Domain.Entities.Application application,
        UpdateApplicationCommand request,
        CancellationToken cancellationToken)
    {
        if (request.AllowOrganizationCreation is null && request.OrganizationCreatorRoleId is null)
        {
            return Result.Success;
        }

        var allow = request.AllowOrganizationCreation ?? application.AllowOrganizationCreation;
        var roleId = request.OrganizationCreatorRoleId is Guid requested
            ? requested == Guid.Empty ? null : requested
            : application.OrganizationCreatorRoleId;

        if (allow == application.AllowOrganizationCreation && roleId == application.OrganizationCreatorRoleId)
        {
            return Result.Success;
        }

        if (allow)
        {
            var codes = await _roleUsability.GetUsableCodesAsync(application.Id, roleId, cancellationToken);
            if (codes is null)
            {
                return ApplicationErrors.OrganizationCreatorRoleInvalid;
            }

            // Whoever creates an organization later receives it with no end.
            var canGrant = await _grantGuard.EnsureCanGrantAsync(
                request.ModifiedBy, PermissionGrantGuard.InsideAnApplication(codes), grantEndsAt: null, cancellationToken);
            if (canGrant.IsError)
            {
                _logger.LogWarning(
                    "Blocked creator role {RoleId} for application {ApplicationId}: actor {ModifiedBy} does not hold every permission the role carries",
                    roleId, application.Id, request.ModifiedBy);
                return canGrant.Errors;
            }
        }

        return application.SetOrganizationCreation(allow, roleId, request.ModifiedBy);
    }

    /// <summary>
    /// Applies the default role for new members (OI-293 P3). Null leaves it as it is, because the
    /// logo upload re-sends the whole body without it; the empty GUID clears it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Checked only when the value changes, so renaming an application that already names a role
    /// does not re-test the administrator saving the rename. A role being set must be this
    /// application's, active and non-empty, and the administrator must hold every permission it
    /// carries: every person entering the application while it is open to everyone receives it
    /// with no guard of its own, so this save is where the authority for every later grant is
    /// checked, as for the organization creator role. Not offered at creation: an application has
    /// no roles of its own when it is created.
    /// </para>
    /// <para>
    /// Opening a restricted application to everyone turns a role named earlier on, with the value
    /// unchanged (REVIEW F7): whoever opens it, or changes the role given, must hold every
    /// permission of the role given from then on, or an administrator who may edit applications
    /// but not grant that role could open the application and enter it to receive the role. A
    /// role not usable now gives nothing, so opening with one is not refused.
    /// </para>
    /// </remarks>
    private async Task<ErrorOr<Success>> ApplyDefaultMemberRoleAsync(
        Auth.Domain.Entities.Application application,
        UpdateApplicationCommand request,
        Guid? storedRoleForEntry,
        CancellationToken cancellationToken)
    {
        var checkedRole = false;
        if (request.DefaultMemberRoleId is Guid requested)
        {
            Guid? roleId = requested == Guid.Empty ? null : requested;
            if (roleId != application.DefaultMemberRoleId)
            {
                if (roleId is Guid role)
                {
                    var codes = await _roleUsability.GetUsableCodesAsync(application.Id, role, cancellationToken);
                    if (codes is null)
                    {
                        return ApplicationErrors.DefaultMemberRoleInvalid;
                    }

                    var canGrant = await EnsureCanGrantDefaultRoleAsync(application, role, codes, request.ModifiedBy, cancellationToken);
                    if (canGrant.IsError)
                    {
                        return canGrant.Errors;
                    }

                    checkedRole = true;
                }

                application.SetDefaultMemberRole(roleId, request.ModifiedBy);
            }
        }

        // The role given from now on, after the access mode and the role above: opening the
        // application, or naming another role while it is open, is checked against this saver.
        if (!checkedRole &&
            application.DefaultMemberRoleForEntry is Guid given &&
            given != storedRoleForEntry)
        {
            var codes = await _roleUsability.GetUsableCodesAsync(application.Id, given, cancellationToken);
            if (codes is not null)
            {
                var canGrant = await EnsureCanGrantDefaultRoleAsync(application, given, codes, request.ModifiedBy, cancellationToken);
                if (canGrant.IsError)
                {
                    return canGrant.Errors;
                }
            }
        }

        return Result.Success;
    }

    private async Task<ErrorOr<Success>> EnsureCanGrantDefaultRoleAsync(
        Auth.Domain.Entities.Application application,
        Guid roleId,
        IReadOnlyList<string> codes,
        Guid modifiedBy,
        CancellationToken cancellationToken)
    {
        // Whoever enters the application receives it with no end.
        var canGrant = await _grantGuard.EnsureCanGrantAsync(
            modifiedBy, PermissionGrantGuard.InsideAnApplication(codes), grantEndsAt: null, cancellationToken);
        if (canGrant.IsError)
        {
            _logger.LogWarning(
                "Blocked default role {RoleId} for application {ApplicationId}: actor {ModifiedBy} does not hold every permission the role carries",
                roleId, application.Id, modifiedBy);
        }

        return canGrant;
    }
}
