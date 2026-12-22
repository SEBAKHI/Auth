using Asp.Versioning;
using Auth.Application.DTOs;
using Auth.Application.Features.Users.ListViews;
using Auth.Domain.Constants;
using Auth_API.Authorization;
using Auth_API.Common;
using Auth_API.Modules.UserManagement.Contracts;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Auth_API.Modules.UserManagement.Controllers;

/// <summary>
/// The saved views of the console's Users page. Every action needs the permission that opens the
/// page, and a view grants nothing on top: the list it opens is asked for as any other.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/Users/views")]
[Authorize]
[RequirePermission(PermissionCodes.Users.Read)]
public class UserListViewsController : ApiController
{
    private readonly ISender _sender;

    public UserListViewsController(ISender sender)
    {
        _sender = sender;
    }

    /// <summary>The caller's own views and every shared one, by name.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<UserListViewDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetViews(CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GetUserListViewsQuery(GetCurrentUserId()), cancellationToken);

        return result.Match(views => Ok(views), errors => Problem(errors));
    }

    /// <summary>Save a view. It is the caller's.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(UserListViewDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateView(
        [FromBody] SaveUserListViewRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(
            new CreateUserListViewCommand(
                GetCurrentUserId(), request.Name, request.Query, request.Layout, request.IsShared),
            cancellationToken);

        return result.Match(
            view => CreatedAtAction(nameof(GetViews), view),
            errors => Problem(errors));
    }

    /// <summary>Replace everything one of the caller's own views holds.</summary>
    [HttpPut("{viewId:guid}")]
    [ProducesResponseType(typeof(UserListViewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateView(
        Guid viewId, [FromBody] SaveUserListViewRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(
            new UpdateUserListViewCommand(
                viewId, GetCurrentUserId(), request.Name, request.Query, request.Layout, request.IsShared),
            cancellationToken);

        return result.Match(view => Ok(view), errors => Problem(errors));
    }

    /// <summary>
    /// Delete one of the caller's own views, or, with <c>users:manage</c>, a shared one of
    /// somebody else's.
    /// </summary>
    [HttpDelete("{viewId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteView(Guid viewId, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(
            new DeleteUserListViewCommand(
                viewId, GetCurrentUserId(), HasPermissionClaim(PermissionCodes.Users.Manage)),
            cancellationToken);

        return result.Match<IActionResult>(_ => NoContent(), errors => Problem(errors));
    }
}
