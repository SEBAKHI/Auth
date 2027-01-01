using Asp.Versioning;
using Auth_API.Authorization;
using Auth_API.Common;
using Auth_API.Modules.Administration.Contracts;
using Auth_API.Modules.ApplicationManagement.Contracts;
using Auth.Application.Features.Applications.CreateApplication;
using Auth.Application.Features.Applications.DeleteApplication;
using Auth.Application.Features.Applications.GetApplicationAccessGrants;
using Auth.Application.Features.Applications.GetApplicationById;
using Auth.Application.Features.Applications.GetApplicationMfaReadiness;
using Auth.Application.Features.Applications.GrantApplicationAccess;
using Auth.Application.Features.Applications.RevokeApplicationAccess;
using Auth.Application.Features.Applications.SetApplicationActive;
using Auth.Application.Features.Applications.GetApplicationOrganizations;
using Auth.Application.Features.Applications.GetApplicationPermissions;
using Auth.Application.Features.Applications.GetApplicationRoles;
using Auth.Application.Features.Applications.GetApplications;
using Auth.Application.Features.Applications.GetApplicationUsers;
using Auth.Application.Features.Applications.GetPublicBranding;
using Auth.Application.Features.Applications.UpdateApplication;
using Auth.Application.Features.Applications.UpdateApplicationAppearance;
using Auth.Application.Features.Applications.UpdateApplicationLoginPanel;
using Auth.Application.Features.Applications.UpdateApplicationLogoHeight;
using Auth.Application.Features.LoginDesigns.GetPublicLoginDesign;
using Auth.Application.DTOs;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Auth_API.Modules.ApplicationManagement.Controllers;

/// <summary>
/// Controller for application management operations.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class ApplicationsController : ApiController
{
    private readonly ISender _sender;

    public ApplicationsController(ISender sender)
    {
        _sender = sender;
    }

    /// <summary>
    /// Get a paginated list of applications.
    /// </summary>
    [HttpGet]
    [RequirePermission(PermissionCodes.Applications.Read)]
    [ProducesResponseType(typeof(PagedApplicationsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetApplications(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? searchTerm = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        var query = new GetApplicationsQuery(pageNumber, pageSize, searchTerm, isActive, sortBy, sortDirection);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            applications => Ok(applications),
            errors => Problem(errors));
    }

    /// <summary>
    /// Public branding for the hosted sign-in pages: the display name, the light
    /// and dark logos, and, for an application with at least one registered
    /// redirect URI, its https home address (the way back from the expired-request
    /// page, OI-145). Anonymous by design — the accounts app calls it during an
    /// authorize flow; unknown and inactive applications are both 404.
    /// </summary>
    [HttpGet("{clientId}/public-branding")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(PublicBrandingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPublicBranding(string clientId, CancellationToken cancellationToken)
    {
        var query = new GetPublicBrandingQuery(clientId);
        var result = await _sender.Send(query, cancellationToken);

        // OI-325: the same for every caller, and read by the application's sign-in pages and on
        // every page that shows its account bar, so a browser may reuse it for a minute: an
        // administrator's change reaches the next visitor within the minute. On the 200 only: a
        // 404 is not kept, so an application switched on a moment ago shows at once, and a
        // passing failure does not last a minute.
        return result.Match(
            branding =>
            {
                Response.AllowPublicReuseForAMinute();
                return Ok(branding);
            },
            errors => Problem(errors));
    }

    /// <summary>
    /// The design an application's sign-in pages show in their panel, rendered for one
    /// language: its own active design, else the platform's. 404 when there is none (the plain
    /// panel), and for an unknown or inactive application.
    /// </summary>
    /// <remarks>
    /// Anonymous, like the branding beside it: the sign-in pages call it before anyone signs in,
    /// and only when the branding names a design. The HTML travels inside JSON, never as a
    /// document of the API's origin, which must not serve markup an administrator wrote. The
    /// page shows it in an isolated frame. Rendering is page rendering: a read with no policy of this
    /// process (Q4, OI-326 B2), named in AnonymousEndpointExemptions, and never the sign-in allowance.
    /// </remarks>
    [HttpGet("{clientId}/login-design")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(PublicLoginDesignDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPublicLoginDesign(
        string clientId,
        [FromQuery] string? lang,
        CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GetPublicLoginDesignQuery(clientId, lang), cancellationToken);

        return result.Match(
            design => Ok(design),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get an application by ID.
    /// </summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionCodes.Applications.Read)]
    [ProducesResponseType(typeof(ApplicationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetApplication(Guid id, CancellationToken cancellationToken)
    {
        var query = new GetApplicationByIdQuery(id);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            application => Ok(application),
            errors => Problem(errors));
    }

    /// <summary>
    /// How ready the application's recent users are for its two-step requirement (S23):
    /// of the users who started a session in it in the last 30 days, how many already have
    /// an authenticator app. The console shows it before an administrator switches the
    /// requirement on. Reads only; names no user.
    /// </summary>
    [HttpGet("{id:guid}/mfa-readiness")]
    [RequirePermission(PermissionCodes.Applications.Read)]
    [ProducesResponseType(typeof(ApplicationMfaReadinessDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetApplicationMfaReadiness(Guid id, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GetApplicationMfaReadinessQuery(id), cancellationToken);

        return result.Match(
            readiness => Ok(readiness),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get all roles for an application.
    /// </summary>
    [HttpGet("{id:guid}/roles")]
    [RequirePermission(PermissionCodes.Applications.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<RoleDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetApplicationRoles(
        Guid id,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        var query = new GetApplicationRolesQuery(id, sortBy, sortDirection);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            roles => Ok(roles),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get all permissions for an application.
    /// </summary>
    [HttpGet("{id:guid}/permissions")]
    [RequirePermission(PermissionCodes.Applications.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<PermissionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetApplicationPermissions(
        Guid id,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        var query = new GetApplicationPermissionsQuery(id, sortBy, sortDirection);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            permissions => Ok(permissions),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get paginated users under an application.
    /// </summary>
    [HttpGet("{id:guid}/users")]
    [RequirePermission(PermissionCodes.Applications.Read)]
    [ProducesResponseType(typeof(PagedApplicationUsersDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetApplicationUsers(
        Guid id,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? searchTerm = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        var query = new GetApplicationUsersQuery(id, pageNumber, pageSize, searchTerm, sortBy, sortDirection);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            users => Ok(users),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get paginated organizations that have an application enabled.
    /// </summary>
    [HttpGet("{id:guid}/organizations")]
    [RequirePermission(PermissionCodes.Applications.Read)]
    [ProducesResponseType(typeof(PagedApplicationOrganizationsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetApplicationOrganizations(
        Guid id,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? searchTerm = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        var query = new GetApplicationOrganizationsQuery(id, pageNumber, pageSize, searchTerm, sortBy, sortDirection);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            organizations => Ok(organizations),
            errors => Problem(errors));
    }

    /// <summary>
    /// Create a new application.
    /// </summary>
    [HttpPost]
    [RequirePermission(PermissionCodes.Applications.Create)]
    [ProducesResponseType(typeof(ApplicationDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> CreateApplication([FromBody] CreateApplicationRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new CreateApplicationCommand(
            request.Code,
            request.Name,
            request.Description,
            request.BaseUrl,
            request.LogoUrl,
            request.ContactEmail,
            request.AllowSelfRegistration,
            request.RequireTwoFactor,
            request.RequireEmailVerification,
            request.SessionTimeoutMinutes,
            request.MaxConcurrentSessions,
            request.RedirectUris,
            request.ReauthenticationMaxAgeMinutes,
            request.AccessMode,
            request.AllowedScopes,
            request.AllowOrganizationCreation,
            request.OrganizationCreatorRoleId,
            request.LogoUrlDark,
            request.PostLogoutRedirectUris,
            request.ConfidentialRedirectUris,
            request.InitiateLoginUri,
            request.BackchannelLogoutUri,
            request.ResourceUri,
            request.DefaultMemberRoleId,
            request.FaviconUrl)
        {
            CreatedBy = userId
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match(
            application => CreatedAtAction(nameof(GetApplication), new { id = application.Id }, application),
            errors => Problem(errors));
    }

    /// <summary>
    /// Update an existing application.
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(PermissionCodes.Applications.Update)]
    [ProducesResponseType(typeof(ApplicationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdateApplication(Guid id, [FromBody] UpdateApplicationRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new UpdateApplicationCommand(
            id,
            request.Name,
            request.Description,
            request.BaseUrl,
            request.LogoUrl,
            request.ContactEmail,
            request.AllowSelfRegistration,
            request.RequireTwoFactor,
            request.RequireEmailVerification,
            request.SessionTimeoutMinutes,
            request.MaxConcurrentSessions,
            request.RedirectUris,
            request.ReauthenticationMaxAgeMinutes,
            request.AccessMode,
            request.AllowedScopes,
            request.AllowOrganizationCreation,
            request.OrganizationCreatorRoleId,
            request.LogoUrlDark,
            request.PostLogoutRedirectUris,
            request.ConfidentialRedirectUris,
            request.InitiateLoginUri,
            request.BackchannelLogoutUri,
            request.ResourceUri,
            request.DefaultMemberRoleId,
            request.FaviconUrl)
        {
            ModifiedBy = userId
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match(
            application => Ok(application),
            errors => Problem(errors));
    }

    /// <summary>
    /// Delete an application.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(PermissionCodes.Applications.Delete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteApplication(Guid id, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new DeleteApplicationCommand(id) { DeletedBy = userId };
        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Switch an application on. Its access mode is left as it was.
    /// </summary>
    [HttpPost("{id:guid}/activate")]
    [RequirePermission(PermissionCodes.Applications.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ActivateApplication(Guid id, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(
            new SetApplicationActiveCommand(id, true) { ModifiedBy = GetCurrentUserId() },
            cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Switch an application off. Nobody signs in and no token refreshes while
    /// it is off, whatever its access mode; its refresh tokens and sessions are
    /// revoked immediately.
    /// </summary>
    [HttpPost("{id:guid}/deactivate")]
    [RequirePermission(PermissionCodes.Applications.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> DeactivateApplication(Guid id, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(
            new SetApplicationActiveCommand(id, false) { ModifiedBy = GetCurrentUserId() },
            cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Switch the application's own appearance on or off, and save it. While it is on, the
    /// accounts pages the application sends people to show it in place of the platform's
    /// appearance, except for the choices it leaves to the platform; switching it off keeps it
    /// saved. The theme follows the platform's rules.
    /// </summary>
    /// <response code="200">Returns the saved switch and appearance</response>
    /// <response code="400">Switched on without a theme, a theme the platform's rules refuse, or an unknown own choice</response>
    [HttpPut("{id:guid}/appearance")]
    [RequirePermission(PermissionCodes.Applications.Update)]
    [ProducesResponseType(typeof(ApplicationAppearanceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdateApplicationAppearance(
        Guid id,
        [FromBody] UpdateApplicationAppearanceRequest request,
        CancellationToken cancellationToken)
    {
        var command = new UpdateApplicationAppearanceCommand(id, request.Enabled, request.Theme?.ToChoices())
        {
            OwnChoices = request.OwnChoices,
            ChangedBy = GetCurrentUserId()
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match(
            appearance => Ok(appearance),
            errors => Problem(errors));
    }

    /// <summary>
    /// Set the height the application's logo is shown at on its sign-in pages: the area it takes
    /// on the page, never the image. Nothing else of the application changes.
    /// </summary>
    /// <response code="200">Returns the saved height</response>
    /// <response code="400">A height outside 24–120 pixels</response>
    [HttpPut("{id:guid}/logo-height")]
    [RequirePermission(PermissionCodes.Applications.Update)]
    [ProducesResponseType(typeof(ApplicationLogoHeightDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdateApplicationLogoHeight(
        Guid id,
        [FromBody] UpdateLogoHeightRequest request,
        CancellationToken cancellationToken)
    {
        var command = new UpdateApplicationLogoHeightCommand(id, request.LogoHeightPx)
        {
            ChangedBy = GetCurrentUserId()
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match(
            saved => Ok(saved),
            errors => Problem(errors));
    }

    /// <summary>
    /// Show or hide the panel beside the sign-in form of the application's pages, and choose
    /// whether the platform's logo stands on them while it is hidden. Hidden, no design shows,
    /// the application's own active design included; that design stays active and shows again
    /// with the panel. A field left out, or null, stays as it is, and nothing else of the
    /// application changes.
    /// </summary>
    /// <response code="200">Returns what is saved</response>
    [HttpPut("{id:guid}/login-panel")]
    [RequirePermission(PermissionCodes.Applications.Update)]
    [ProducesResponseType(typeof(ApplicationLoginPanelDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdateApplicationLoginPanel(
        Guid id,
        [FromBody] UpdateApplicationLoginPanelRequest request,
        CancellationToken cancellationToken)
    {
        var command = new UpdateApplicationLoginPanelCommand(id, request.Shown, request.PlatformLogoShown)
        {
            ChangedBy = GetCurrentUserId()
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match(
            saved => Ok(saved),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get the application's access list — the users individually invited to it.
    /// </summary>
    [HttpGet("{id:guid}/access")]
    [RequirePermission(PermissionCodes.Applications.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<ApplicationAccessGrantDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetApplicationAccess(Guid id, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GetApplicationAccessGrantsQuery(id), cancellationToken);

        return result.Match(
            grants => Ok(grants),
            errors => Problem(errors));
    }

    /// <summary>
    /// Invite a user to the application, optionally with a role scoped to it.
    /// </summary>
    [HttpPost("{id:guid}/access")]
    [RequirePermission(PermissionCodes.Applications.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GrantApplicationAccess(
        Guid id,
        [FromBody] GrantApplicationAccessRequest request,
        CancellationToken cancellationToken)
    {
        var command = new GrantApplicationAccessCommand(
            id, request.UserId, request.RoleId, request.ExpiresAt, request.Note)
        {
            GrantedBy = GetCurrentUserId()
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Withdraw a user's invitation. Their tokens and sessions for this
    /// application are revoked; other applications are untouched.
    /// </summary>
    [HttpDelete("{id:guid}/access/{userId:guid}")]
    [RequirePermission(PermissionCodes.Applications.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> RevokeApplicationAccess(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var command = new RevokeApplicationAccessCommand(id, userId)
        {
            RevokedBy = GetCurrentUserId()
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }
}
