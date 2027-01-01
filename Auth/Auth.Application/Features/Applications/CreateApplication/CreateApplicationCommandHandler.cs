using Auth.Application.Common;
using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Auth.Application.DTOs;
using Auth.Application.Interfaces;
using ApplicationEntity = Auth.Domain.Entities.Application;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Applications.CreateApplication;

/// <summary>
/// Handler for creating a new application.
/// </summary>
public class CreateApplicationCommandHandler : IRequestHandler<CreateApplicationCommand, ErrorOr<ApplicationDto>>
{
    private readonly IApplicationRepository _applicationRepository;
    private readonly IImageUrlComposer _imageUrlComposer;
    private readonly ImageReferenceGuard _imageReferenceGuard;
    private readonly IPublisher _publisher;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly ILogger<CreateApplicationCommandHandler> _logger;

    public CreateApplicationCommandHandler(
        IApplicationRepository applicationRepository,
        IImageUrlComposer imageUrlComposer,
        ImageReferenceGuard imageReferenceGuard,
        IPublisher publisher,
        IDomainEventDispatcher eventDispatcher,
        ILogger<CreateApplicationCommandHandler> logger)
    {
        _applicationRepository = applicationRepository;
        _imageUrlComposer = imageUrlComposer;
        _imageReferenceGuard = imageReferenceGuard;
        _publisher = publisher;
        _eventDispatcher = eventDispatcher;
        _logger = logger;
    }

    public async Task<ErrorOr<ApplicationDto>> Handle(CreateApplicationCommand request, CancellationToken cancellationToken)
    {
        // Check for duplicate code
        if (await _applicationRepository.ExistsByCodeAsync(request.Code, cancellationToken))
        {
            return ApplicationErrors.DuplicateCode(request.Code);
        }

        // Create application
        var application = ApplicationEntity.Create(
            request.Code,
            request.Name,
            request.Description,
            request.BaseUrl,
            request.CreatedBy);

        // Set additional properties using reflection or update method
        // Since Application.Create sets defaults, we need to update with custom values.
        // The logo is stored as a key, never as a composed absolute URL (same
        // normalization as the update path); external URLs pass through.
        application.Update(
            request.Name,
            request.Description,
            request.BaseUrl,
            _imageUrlComposer.Decompose(request.LogoUrl),
            _imageUrlComposer.Decompose(string.IsNullOrEmpty(request.LogoUrlDark) ? null : request.LogoUrlDark),
            request.ContactEmail,
            request.AllowSelfRegistration,
            request.RequireTwoFactor,
            request.RequireEmailVerification,
            request.SessionTimeoutMinutes,
            request.MaxConcurrentSessions,
            request.AccessMode,
            request.CreatedBy,
            request.ReauthenticationMaxAgeMinutes);

        application.SetFaviconUrl(_imageUrlComposer.Decompose(request.FaviconUrl), request.CreatedBy);

        // Null means "no allowlist yet"; a list registers it up front so an
        // application can be created ready for the authorization-code flow.
        if (request.RedirectUris is not null)
        {
            application.SetRedirectUris(request.RedirectUris, request.CreatedBy);
        }

        // Same for the post-logout allowlist: null registers none.
        if (request.PostLogoutRedirectUris is not null)
        {
            application.SetPostLogoutRedirectUris(request.PostLogoutRedirectUris, request.CreatedBy);
        }

        // Same for the server-side allowlist (OI-171); an address may not be in both sign-in lists.
        if (request.ConfidentialRedirectUris is not null)
        {
            application.SetConfidentialRedirectUris(request.ConfidentialRedirectUris, request.CreatedBy);
        }

        var disjoint = application.EnsureRedirectListsDisjoint();
        if (disjoint.IsError)
        {
            return disjoint.Errors;
        }

        // Null or blank registers none (OI-192).
        if (!string.IsNullOrWhiteSpace(request.InitiateLoginUri))
        {
            application.SetInitiateLoginUri(request.InitiateLoginUri, request.CreatedBy);
        }

        // Null or blank registers none (OI-155 PR B2): the application is not told of ended sessions.
        if (!string.IsNullOrWhiteSpace(request.BackchannelLogoutUri))
        {
            application.SetBackchannelLogoutUri(request.BackchannelLogoutUri, request.CreatedBy);
        }

        // Null or blank registers none (OI-293 P1): the resource parameter is ignored. One address
        // names one application, deleted ones included; the unique index is this check's backstop.
        if (!string.IsNullOrWhiteSpace(request.ResourceUri))
        {
            application.SetResourceUri(request.ResourceUri, request.CreatedBy);
            if (await _applicationRepository.IsResourceUriInUseAsync(
                    application.ResourceUri!, exceptApplicationId: null, cancellationToken))
            {
                return ApplicationErrors.ResourceUriInUse;
            }
        }

        // Null means none: a new application is granted openid only until an
        // administrator allows more.
        if (request.AllowedScopes is not null)
        {
            var scopes = application.SetAllowedScopes(request.AllowedScopes, request.CreatedBy);
            if (scopes.IsError)
            {
                return scopes.Errors;
            }
        }

        // Organization creation stays off at creation: its creator role must be
        // one of this application's roles, and none can exist before the
        // application does. Refused, not ignored, so a caller is not told "saved".
        if (request.AllowOrganizationCreation == true ||
            request.OrganizationCreatorRoleId is Guid creatorRoleId && creatorRoleId != Guid.Empty)
        {
            return ApplicationErrors.OrganizationCreatorRoleInvalid;
        }

        // The default role for members (OI-293 P3) likewise: none of the application's roles exists yet.
        if (request.DefaultMemberRoleId is Guid defaultRoleId && defaultRoleId != Guid.Empty)
        {
            return ApplicationErrors.DefaultMemberRoleInvalid;
        }

        // Last before the write, so a request refused above claims nothing.
        // Each slot is claimed on its own: a new upload key must be the actor's.
        foreach (var incoming in new[] { request.LogoUrl, request.LogoUrlDark, request.FaviconUrl })
        {
            var logo = await _imageReferenceGuard.EnsureCanStoreAsync(
                string.IsNullOrEmpty(incoming) ? null : incoming, stored: null, request.CreatedBy, cancellationToken);
            if (logo.IsError)
            {
                return logo.Errors;
            }
        }

        await _applicationRepository.CreateAsync(application, cancellationToken);

        _logger.LogInformation(
            "Application created: {ApplicationId} ({ApplicationCode}) by {CreatedBy}",
            application.Id, application.Code, request.CreatedBy);

        // An application born requiring two steps is recorded like a later switch-on: the
        // entity raised it when the requirement left its default (S23, AM11).
        await _eventDispatcher.DispatchEventsAsync(application, CancellationToken.None);

        // The lists an application is born with are recorded like any later change to them.
        var listsChanged = new ApplicationRedirectUrisChangedEvent(
            Guid.NewGuid(),
            application.Id,
            application.Code,
            RedirectListChange.Between([], application.RedirectUris),
            RedirectListChange.Between([], application.ConfidentialRedirectUris),
            RedirectListChange.Between([], application.PostLogoutRedirectUris),
            request.CreatedBy,
            DateTimeOffset.UtcNow,
            BackchannelLogoutUri: LaunchAddressChange.Between(null, application.BackchannelLogoutUri),
            ResourceUri: LaunchAddressChange.Between(null, application.ResourceUri));
        if (listsChanged.HasChanges)
        {
            await _publisher.Publish(listsChanged, CancellationToken.None);
        }

        // So are the launch addresses it is born with (OI-192), as a change from none.
        var launchAddressesChanged = new ApplicationLaunchAddressesChangedEvent(
            Guid.NewGuid(),
            application.Id,
            application.Code,
            LaunchAddressChange.Between(null, application.InitiateLoginUri),
            LaunchAddressChange.Between(null, application.BaseUrl),
            request.CreatedBy,
            DateTimeOffset.UtcNow);
        if (launchAddressesChanged.HasChanges)
        {
            await _publisher.Publish(launchAddressesChanged, CancellationToken.None);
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
            // Always off at creation: the creator role must be one of this
            // application's roles, and none exists before the application does.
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
}
