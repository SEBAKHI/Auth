using Asp.Versioning;
using Auth.Application.Features.Users.CheckNewAddresses;
using Auth.Application.Features.Users.CreateUsers;
using Auth.Application.Features.Users.GetUserCreationOptions;
using Auth.Application.Features.Users.SendWelcomeMessage;
using Auth.Shared.Http.ErrorContract;
using Auth_API.Authorization;
using Auth_API.Common;
using Auth_API.Common.Filters;
using Auth_API.Modules.UserManagement.Contracts;
using Auth.Application.Features.AccountDeletion.RequestAccountDeletion;
using Auth.Application.Features.AccountDeletion.SendDeletionReauthCode;
using Auth.Application.Features.Users.ActivateAccount;
using Auth.Application.Features.Users.AssignRole;
using Auth.Application.Features.Users.CreateUser;
using Auth.Application.Features.Users.DeactivateAccount;
using Auth.Application.Features.Users.DeleteUser;
using Auth.Application.Features.Organizations.GetUserOrganizations;
using Auth.Application.Features.Users.GetMyApplications;
using Auth.Application.Features.Users.GetUserApplications;
using Auth.Application.Features.Users.GetUserById;
using Auth.Application.Features.Users.GetUserOrganizationRoles;
using Auth.Application.Features.Users.GetUserPermissions;
using Auth.Application.Features.Users.GetUserRoles;
using Auth.Application.Features.Users.GetUsers;
using Auth.Application.Features.Users.GrantUserPermission;
using Auth.Application.Features.Users.HardDeleteUser;
using Auth.Application.Features.Users.LockAccount;
using Auth.Application.Features.Users.RemoveProfileImage;
using Auth.Application.Features.Users.RemoveUserRole;
using Auth.Application.Features.Users.ResetUserTwoFactor;
using Auth.Application.Features.Users.SendUserPasswordReset;
using Auth.Application.Features.Users.RevokeUserPermission;
using Auth.Application.Features.Users.SetAccountType;
using Auth.Application.Features.Users.SetProfileImage;
using Auth.Application.Features.Users.UiPreferences;
using Auth.Application.Features.Users.UnlockAccount;
using Auth.Application.Features.Users.UpdateProfile;
using Auth.Application.Features.Users.UpdateUser;
using Auth.Application.DTOs;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Shared.RateLimiting;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Auth_API.Modules.UserManagement.Controllers;

/// <summary>
/// Controller for user management operations.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class UsersController : ApiController
{
    private readonly ISender _sender;

    public UsersController(ISender sender)
    {
        _sender = sender;
    }

    /// <summary>
    /// Get all users with pagination. <paramref name="includeDeleted"/> widens
    /// the result to soft-deleted accounts, and <paramref name="onlyDeleted"/>
    /// keeps nothing else; both require platform user management permission on
    /// top of read access.
    /// </summary>
    /// <remarks>
    /// Every filter narrows the whole list, not the page, and all the ones given apply together.
    /// <paramref name="status"/> picks among live accounts; with <paramref name="includeDeleted"/>
    /// the deleted ones are added to them.
    /// <paramref name="permissionId"/> keeps everyone who can use the permission, the holders of a
    /// wildcard that covers it included. <paramref name="applicationId"/> keeps the people attached
    /// to the application and those who signed in to it, and requires <c>applications:read</c> on
    /// top of read access. <paramref name="withoutRoleId"/> and
    /// <paramref name="withoutPermissionId"/> leave out the accounts that already hold it by a
    /// direct assignment, for a screen that is about to assign it.
    /// </remarks>
    [HttpGet]
    [RequirePermission(PermissionCodes.Users.Read)]
    [ProducesResponseType(typeof(PagedUsersDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetUsers(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? searchTerm = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        [FromQuery] bool includeDeleted = false,
        [FromQuery] bool onlyDeleted = false,
        [FromQuery] UserStatus[]? status = null,
        [FromQuery] Guid? roleId = null,
        [FromQuery] Guid? permissionId = null,
        [FromQuery] Guid? applicationId = null,
        [FromQuery] Guid? organizationId = null,
        [FromQuery] AccountType? accountType = null,
        [FromQuery] bool? twoFactorEnabled = null,
        [FromQuery] bool? neverSignedIn = null,
        [FromQuery] bool? hasPassword = null,
        [FromQuery] DateTime? lastLoginFrom = null,
        [FromQuery] DateTime? lastLoginBefore = null,
        [FromQuery] DateTime? createdFrom = null,
        [FromQuery] DateTime? createdBefore = null,
        [FromQuery] Guid? withoutRoleId = null,
        [FromQuery] Guid? withoutPermissionId = null,
        CancellationToken cancellationToken = default)
    {
        if ((includeDeleted || onlyDeleted) && !HasPermissionClaim(PermissionCodes.Users.Manage))
        {
            return Problem([Auth.Domain.Errors.UserErrors.DeletedUsersViewNotAllowed]);
        }

        // Names the people of one application, those who only signed in to it included: what
        // that application's own pages ask applications:read for.
        if (applicationId is not null && !HasPermissionClaim(PermissionCodes.Applications.Read))
        {
            return Problem([Auth.Domain.Errors.AuthErrors.PermissionDenied(PermissionCodes.Applications.Read)]);
        }

        var query = new GetUsersQuery(pageNumber, pageSize, searchTerm, sortBy, sortDirection, includeDeleted)
        {
            ActorId = GetCurrentUserId(),
            OnlyDeleted = onlyDeleted,
            Statuses = status ?? [],
            RoleId = roleId,
            PermissionId = permissionId,
            ApplicationId = applicationId,
            OrganizationId = organizationId,
            AccountType = accountType,
            TwoFactorEnabled = twoFactorEnabled,
            NeverSignedIn = neverSignedIn,
            HasPassword = hasPassword,
            LastLoginFrom = lastLoginFrom,
            LastLoginBefore = lastLoginBefore,
            CreatedFrom = createdFrom,
            CreatedBefore = createdBefore,
            WithoutRoleId = withoutRoleId,
            WithoutPermissionId = withoutPermissionId
        };
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            users => Ok(users),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get a user by ID.
    /// </summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionCodes.Users.Read)]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetUser(Guid id, CancellationToken cancellationToken)
    {
        var query = new GetUserByIdQuery(id) { ActorId = GetCurrentUserId() };
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            user => Ok(user),
            errors => Problem(errors));
    }

    /// <summary>
    /// Create a new user.
    /// The account is created with no role; roles are assigned afterwards with
    /// <c>POST api/v1/users/{id}/roles</c>.
    /// </summary>
    [HttpPost]
    [RequirePermission(PermissionCodes.Users.Create)]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> CreateUser([FromBody] CreateUserRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new CreateUserCommand(
            request.Email,
            request.Password,
            request.FirstName,
            request.LastName,
            request.PhoneNumber,
            request.PreferredLanguage,
            request.TimeZone,
            request.Theme,
            request.RequirePasswordChange,
            request.AccountType)
        {
            CreatedBy = userId
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match(
            user => CreatedAtAction(nameof(GetUser), new { id = user.Id }, user),
            errors => Problem(errors));
    }

    /// <summary>
    /// What the page that adds several people needs before it offers anything: whether email sending is
    /// on, and the most people each way takes.
    /// </summary>
    [HttpGet("creation-options")]
    [RequirePermission(PermissionCodes.Users.Create)]
    [ProducesResponseType(typeof(UserCreationOptions), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetCreationOptions(CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GetUserCreationOptionsQuery(), cancellationToken);
        return result.Match(options => Ok(options), errors => Problem(errors));
    }

    /// <summary>
    /// Checks the addresses a batch is about to add, before anything is saved: free, taken, or not an
    /// address. Saving checks them again.
    /// </summary>
    [HttpPost("bulk/check")]
    [RequirePermission(PermissionCodes.Users.Create)]
    [EnableRateLimiting("login")]
    [RateLimitByNetwork]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(IReadOnlyList<AddressCheck>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> CheckNewAddresses([FromBody] CheckNewAddressesRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new CheckNewAddressesQuery(request.Emails ?? []), cancellationToken);
        return result.Match(checks => Ok(checks), errors => Problem(errors));
    }

    /// <summary>
    /// Adds up to 20 people by manual entry, each with the password the administrator hands over. Each
    /// person passes the checks of <c>POST api/v1/users</c>, and the role those of
    /// <c>POST api/v1/users/{id}/roles</c>; the response lists who was added and who was refused.
    /// </summary>
    [HttpPost("bulk")]
    [StopsWithItsCaller("It stops between two people, and each person it reached is complete")]
    [RequirePermission(PermissionCodes.Users.Create)]
    [EnableRateLimiting("login")]
    [RateLimitByNetwork]
    [ProducesResponseType(typeof(BulkCreationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateUsers(
        [FromBody] BulkCreateUsersRequest request,
        [FromServices] ProblemText problemText,
        CancellationToken cancellationToken)
    {
        var people = request.ToAccounts();
        if (people.Any(person => person.RoleId is not null) && !HasPermissionClaim(PermissionCodes.Users.ManageRoles))
        {
            return Problem([Auth.Domain.Errors.AuthErrors.PermissionDenied(PermissionCodes.Users.ManageRoles)]);
        }

        var result = await _sender.Send(
            new CreateUsersCommand(people, request.RequirePasswordChange ?? true)
            {
                CreatedBy = GetCurrentUserId(),
                ActorSessionId = GetCurrentSessionId()
            },
            cancellationToken);

        return result.Match(outcome => Ok(BulkCreationResponse.From(outcome, problemText, Response)), errors => Problem(errors));
    }

    /// <summary>
    /// Adds up to 100 people without a password, and sends each the welcome message: the account is
    /// ready, and they sign in with a code sent to the address. A role that gives authority over the
    /// platform is refused for the whole request.
    /// </summary>
    [HttpPost("bulk/welcome")]
    [StopsWithItsCaller("It stops between two people, and each person it reached is complete")]
    [RequirePermission(PermissionCodes.Users.Create)]
    [EnableRateLimiting("login")]
    [RateLimitByNetwork]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(BulkCreationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateUsersWithWelcome(
        [FromBody] BulkCreateUsersRequest request,
        [FromServices] ProblemText problemText,
        CancellationToken cancellationToken)
    {
        var people = request.ToAccounts(withPasswords: false);
        if (people.Any(person => person.RoleId is not null) && !HasPermissionClaim(PermissionCodes.Users.ManageRoles))
        {
            return Problem([Auth.Domain.Errors.AuthErrors.PermissionDenied(PermissionCodes.Users.ManageRoles)]);
        }

        var result = await _sender.Send(
            new CreateUsersWithWelcomeCommand(people)
            {
                CreatedBy = GetCurrentUserId(),
                ActorSessionId = GetCurrentSessionId()
            },
            cancellationToken);

        return result.Match(outcome => Ok(BulkCreationResponse.From(outcome, problemText, Response)), errors => Problem(errors));
    }

    /// <summary>
    /// Sends the welcome message again to an account's own address. It carries no secret.
    /// </summary>
    [HttpPost("{id:guid}/welcome")]
    [RequirePermission(PermissionCodes.Users.Create)]
    [EnableRateLimiting("login")]
    [RateLimitByNetwork]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SendWelcomeMessage(Guid id, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(
            new SendWelcomeMessageCommand(id) { RequestedBy = GetCurrentUserId() }, cancellationToken);
        return result.Match<IActionResult>(_ => NoContent(), errors => Problem(errors));
    }

    /// <summary>
    /// Update an existing user.
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(PermissionCodes.Users.Update)]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdateUser(Guid id, [FromBody] UpdateUserRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new UpdateUserCommand(
            id,
            request.FirstName,
            request.LastName,
            request.PhoneNumber,
            request.PreferredLanguage,
            request.TimeZone,
            request.Theme)
        {
            ModifiedBy = userId
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match(
            user => Ok(user),
            errors => Problem(errors));
    }

    /// <summary>
    /// Delete a user.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(PermissionCodes.Users.Delete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> DeleteUser(Guid id, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new DeleteUserCommand(id) { DeletedBy = userId, ActorSessionId = GetCurrentSessionId() };
        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Permanently delete a soft-deleted user and every dependent record
    /// (sessions, tokens, assignments, memberships, notifications and audit
    /// trail). Irreversible; requires platform user management permission and
    /// only applies to accounts that were already deleted.
    /// </summary>
    [HttpDelete("{id:guid}/permanent")]
    [RequirePermission(PermissionCodes.Users.Purge)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> HardDeleteUser(Guid id, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new HardDeleteUserCommand(id) { DeletedBy = userId, ActorSessionId = GetCurrentSessionId() };
        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Assign a role to a user.
    /// </summary>
    [HttpPost("{id:guid}/roles")]
    [RequirePermission(PermissionCodes.Users.ManageRoles)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> AssignRole(Guid id, [FromBody] AssignRoleRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new AssignRoleCommand(id, request.RoleId, request.ExpiresAt)
        {
            AssignedBy = userId,
            ActorSessionId = GetCurrentSessionId()
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get all roles assigned to a user.
    /// </summary>
    [HttpGet("{id:guid}/roles")]
    [RequirePermission(PermissionCodes.Users.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<UserRoleDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetUserRoles(
        Guid id,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        var query = new GetUserRolesQuery(id, sortBy, sortDirection) { ActorId = GetCurrentUserId() };
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            roles => Ok(roles),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get the application roles a user holds through organizations: each with its
    /// organization, application and role. Read-only here; they are managed on the
    /// organization's member page. Gated like <c>/organizations</c>.
    /// </summary>
    [HttpGet("{id:guid}/organization-roles")]
    [RequirePermission(PermissionCodes.Users.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<UserOrganizationRoleDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetUserOrganizationRoles(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var result = await _sender.Send(new GetUserOrganizationRolesQuery(id), cancellationToken);

        return result.Match(
            roles => Ok(roles),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get all organizations a user is a member of.
    /// </summary>
    [HttpGet("{id:guid}/organizations")]
    [RequirePermission(PermissionCodes.Users.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<OrganizationSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetUserOrganizations(
        Guid id,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        var query = new GetUserOrganizationsQuery(id, sortBy, sortDirection);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            organizations => Ok(organizations),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get all applications a user has access to.
    /// </summary>
    [HttpGet("{id:guid}/applications")]
    [RequirePermission(PermissionCodes.Users.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<UserApplicationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetUserApplications(
        Guid id,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        var query = new GetUserApplicationsQuery(id, sortBy, sortDirection);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            applications => Ok(applications),
            errors => Problem(errors));
    }

    /// <summary>
    /// Remove a role from a user.
    /// </summary>
    /// <param name="applicationId">
    /// The application the assignment is scoped to; omitted for a platform-wide
    /// assignment. The same role may be held at both scopes, and this removes the
    /// one named, so it must be the scope the user's role list reports.
    /// </param>
    [HttpDelete("{id:guid}/roles/{roleId:guid}")]
    [RequirePermission(PermissionCodes.Users.ManageRoles)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> RemoveRole(
        Guid id,
        Guid roleId,
        [FromQuery] Guid? applicationId,
        CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new RemoveUserRoleCommand(id, roleId, applicationId) { RemovedBy = userId };
        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get all direct permissions granted to a user.
    /// </summary>
    [HttpGet("{id:guid}/permissions")]
    [RequirePermission(PermissionCodes.Users.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<UserPermissionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetUserPermissions(
        Guid id,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        var query = new GetUserPermissionsQuery(id, sortBy, sortDirection) { ActorId = GetCurrentUserId() };
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            permissions => Ok(permissions),
            errors => Problem(errors));
    }

    /// <summary>
    /// Grant a permission directly to a user.
    /// </summary>
    [HttpPost("{id:guid}/permissions")]
    [RequirePermission(PermissionCodes.Users.ManagePermissions)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GrantPermission(Guid id, [FromBody] GrantPermissionRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new GrantUserPermissionCommand(id, request.PermissionId, request.ApplicationId, request.ExpiresAt)
        {
            GrantedBy = userId,
            ActorSessionId = GetCurrentSessionId()
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Revoke a permission from a user.
    /// </summary>
    /// <param name="applicationId">
    /// The application the grant is scoped to; omitted for a platform-wide grant.
    /// The same permission may be granted at both scopes, and this revokes the one
    /// named, so it must be the scope the user's permission list reports.
    /// </param>
    [HttpDelete("{id:guid}/permissions/{permissionId:guid}")]
    [RequirePermission(PermissionCodes.Users.ManagePermissions)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> RevokePermission(
        Guid id,
        Guid permissionId,
        [FromQuery] Guid? applicationId,
        CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new RevokeUserPermissionCommand(id, permissionId, applicationId) { RevokedBy = userId };
        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Lock a user account.
    /// </summary>
    [HttpPost("{id:guid}/lock")]
    [RequirePermission(PermissionCodes.Users.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> LockAccount(Guid id, [FromBody] LockAccountRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new LockAccountCommand(
            id,
            request.Reason,
            request.LockDurationMinutes,
            userId);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Unlock a user account.
    /// </summary>
    [HttpPost("{id:guid}/unlock")]
    [RequirePermission(PermissionCodes.Users.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UnlockAccount(Guid id, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new UnlockAccountCommand(id, userId);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Removes another account's second factor, for an owner who lost both the
    /// authenticator and the recovery codes. Every session and token of the account
    /// is revoked, its owner is told by email, and its next sign-in sets a factor
    /// up again.
    /// </summary>
    /// <remarks>
    /// 403 <c>Auth.ReauthenticationRequired</c> first, when the caller's own session
    /// is older than <c>TwoFactor:ReauthenticationMaxAgeMinutes</c> or did not prove
    /// two factors — whatever the enforcement switch says. 403
    /// <c>TwoFactor.ResetNotPermitted</c> for the caller's own account, the system
    /// account, or an account holding platform permissions the caller's own do not
    /// cover. 400 <c>User.TwoFactorNotEnabled</c> when there is nothing to reset.
    /// 403 <c>TwoFactor.PasswordResetRequiredFirst</c> when the factor reached the
    /// consecutive-failure limit and the account's owner has not reset the password
    /// since: whoever drove it there knew the password (X12). Nothing is revoked then.
    /// Rate-limited by the <c>login</c> policy, like the self endpoints.
    /// </remarks>
    [HttpPost("{id:guid}/two-factor/reset")]
    [RequirePermission(PermissionCodes.Users.ResetTwoFactor)]
    [EnableRateLimiting("login")]
    [RateLimitByNetwork]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ResetTwoFactor(Guid id, CancellationToken cancellationToken)
    {
        var command = new ResetUserTwoFactorCommand(id, GetCurrentUserId(), GetCurrentSessionId());

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Sends a password reset link to the account's own address (S13): the console's "send reset
    /// link". The link goes to the account's address only; the caller never sees it.
    /// </summary>
    /// <remarks>
    /// Signed in, so no bot check: the anonymous forgot-password request carries one, and this
    /// button used to call it. One live link per account, as there: while one is live nothing is
    /// reissued and the answer is the same. An issued link is audited
    /// (<c>password.reset_link_issued</c>), the account as subject and the caller as performer.
    /// Rate-limited by the <c>login</c> policy, like the anonymous request.
    /// </remarks>
    [HttpPost("{id:guid}/password-reset")]
    [RequirePermission(PermissionCodes.Users.Manage)]
    [EnableRateLimiting("login")]
    [RateLimitByNetwork]
    [ProducesResponseType(typeof(PasswordResetLinkResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SendPasswordReset(Guid id, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new SendUserPasswordResetCommand(id, GetCurrentUserId()), cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Activate a user account.
    /// </summary>
    [HttpPost("{id:guid}/activate")]
    [RequirePermission(PermissionCodes.Users.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ActivateAccount(Guid id, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new ActivateAccountCommand(id, userId);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Deactivate a user account.
    /// </summary>
    [HttpPost("{id:guid}/deactivate")]
    [RequirePermission(PermissionCodes.Users.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> DeactivateAccount(Guid id, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new DeactivateAccountCommand(id, userId);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Move an account to the team or to the people who use the applications. It changes which list
    /// shows the account and nothing it may do. An account that holds a permission on the platform is
    /// in the team's list and stays there; any other moves either way.
    /// </summary>
    [HttpPut("{id:guid}/account-type")]
    [RequirePermission(PermissionCodes.Users.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> SetAccountType(
        Guid id, [FromBody] SetAccountTypeRequest request, CancellationToken cancellationToken)
    {
        var command = new SetAccountTypeCommand(id, request.AccountType, GetCurrentUserId());

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get the current authenticated user's profile.
    /// </summary>
    [HttpGet("me")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMyProfile(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var query = new GetUserByIdQuery(userId) { ActorId = userId };
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            user => Ok(user),
            errors => Problem(errors));
    }

    /// <summary>
    /// Update the current authenticated user's profile.
    /// This is a self-service endpoint that doesn't require admin permissions.
    /// </summary>
    [HttpPut("me")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> UpdateMyProfile([FromBody] UpdateProfileRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var command = new UpdateProfileCommand(
            userId,
            request.FirstName,
            request.LastName,
            request.PhoneNumber,
            request.PreferredLanguage,
            request.TimeZone,
            request.Theme);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match(
            user => Ok(user),
            errors => Problem(errors));
    }

    /// <summary>Sets the current user's profile image to a previously uploaded image key.</summary>
    [HttpPut("me/profile-image")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> SetMyProfileImage(
        [FromBody] SetProfileImageRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var result = await _sender.Send(
            new SetProfileImageCommand(userId, request.ImageKey, userId), cancellationToken);

        return result.Match(_ => NoContent(), errors => Problem(errors));
    }

    /// <summary>Clears the current user's profile image.</summary>
    [HttpDelete("me/profile-image")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> RemoveMyProfileImage(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var result = await _sender.Send(
            new RemoveProfileImageCommand(userId, userId), cancellationToken);

        return result.Match(_ => NoContent(), errors => Problem(errors));
    }

    /// <summary>
    /// Lists the applications the current user can open from IAM's Home (UI batch item 12):
    /// the ones the sign-in gate admits them to that offer a way in, each with its launch
    /// address. Self-service and unpermissioned, like the profile: the user comes from the
    /// access token, and there is no parameter that could name anyone else.
    /// </summary>
    [HttpGet("me/applications")]
    [ProducesResponseType(typeof(IReadOnlyList<MyApplicationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMyApplications(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var result = await _sender.Send(new GetMyApplicationsQuery(userId), cancellationToken);

        return result.Match(
            applications => Ok(applications),
            errors => Problem(errors));
    }

    /// <summary>
    /// Gets the current user's client display preferences, as a key → value map.
    /// Self-service and unpermissioned: these are the caller's own view settings
    /// (table column layouts today), never anyone else's.
    /// </summary>
    [HttpGet("me/ui-preferences")]
    [ProducesResponseType(typeof(IReadOnlyDictionary<string, string>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMyUiPreferences(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var result = await _sender.Send(new GetMyUiPreferencesQuery(userId), cancellationToken);

        return result.Match(
            preferences => Ok(preferences),
            errors => Problem(errors));
    }

    /// <summary>
    /// Stores or replaces one of the current user's display preferences. The key
    /// is namespace-restricted and both key and value are length-capped, so the
    /// endpoint cannot be used as general-purpose storage.
    /// </summary>
    [HttpPut("me/ui-preferences/{key}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetMyUiPreference(
        string key,
        [FromBody] SetUiPreferenceRequest request,
        CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var result = await _sender.Send(
            new SetMyUiPreferenceCommand(userId, key, request.Value), cancellationToken);

        return result.Match(_ => NoContent(), errors => Problem(errors));
    }

    /// <summary>Removes one of the current user's display preferences.</summary>
    [HttpDelete("me/ui-preferences/{key}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> DeleteMyUiPreference(
        string key,
        CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var result = await _sender.Send(
            new DeleteMyUiPreferenceCommand(userId, key), cancellationToken);

        return result.Match(_ => NoContent(), errors => Problem(errors));
    }

    /// <summary>Sets a user's profile image (admin).</summary>
    [HttpPut("{id:guid}/profile-image")]
    [RequirePermission(PermissionCodes.Users.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetUserProfileImage(
        Guid id, [FromBody] SetProfileImageRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(
            new SetProfileImageCommand(id, request.ImageKey, GetCurrentUserId()), cancellationToken);

        return result.Match(_ => NoContent(), errors => Problem(errors));
    }

    /// <summary>Clears a user's profile image (admin).</summary>
    [HttpDelete("{id:guid}/profile-image")]
    [RequirePermission(PermissionCodes.Users.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveUserProfileImage(Guid id, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(
            new RemoveProfileImageCommand(id, GetCurrentUserId()), cancellationToken);

        return result.Match(_ => NoContent(), errors => Problem(errors));
    }

    /// <summary>
    /// Requests deletion of the current authenticated user's account (two-phase:
    /// a 30-day recoverable grace window, then irreversible destruction).
    /// Requires fresh re-authentication with the verification code emailed by
    /// <see cref="SendMyDeletionCode"/> — the same mailbox-possession factor the
    /// public no-login wizard uses, for every account. On success the account is
    /// deactivated immediately and every session is revoked.
    /// </summary>
    [HttpPost("me/deletion")]
    [EnableRateLimiting("login")]
    [ProducesResponseType(typeof(AccountDeletionRequestedResult), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RequestMyAccountDeletion(
        [FromBody] RequestAccountDeletionRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var result = await _sender.Send(
            new RequestAccountDeletionCommand(userId, request.OtpCode), cancellationToken);

        return result.Match<IActionResult>(
            response => Accepted(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Emails a deletion verification code to the current authenticated user —
    /// step one of every in-app deletion request.
    /// </summary>
    [HttpPost("me/deletion/send-code")]
    [EnableRateLimiting("login")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SendMyDeletionCode(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var result = await _sender.Send(new SendDeletionReauthCodeCommand(userId), cancellationToken);

        return result.Match<IActionResult>(
            _ => Accepted(),
            errors => Problem(errors));
    }
}
