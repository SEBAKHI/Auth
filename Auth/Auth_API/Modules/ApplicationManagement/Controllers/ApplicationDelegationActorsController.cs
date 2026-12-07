using Asp.Versioning;
using Auth_API.Authorization;
using Auth_API.Common;
using Auth_API.Modules.ApplicationManagement.Contracts;
using Auth.Application.DTOs;
using Auth.Application.Features.Applications.DelegationActors;
using Auth.Domain.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Auth_API.Modules.ApplicationManagement.Controllers;

/// <summary>
/// An application's delegated access (OI-293, OAuth token exchange): which actor applications may
/// act here for their own signed-in users, each with that person's own permissions in this
/// application. Every application starts closed to every actor.
/// </summary>
/// <remarks>
/// Read with the application itself; opened and closed by whoever may edit it. An actor application
/// is one that holds a delegation key, which only a holder of <c>applications:update</c> as well
/// as <c>apikeys:create</c> can create, so both halves stay with one authority.
/// </remarks>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/applications/{applicationId:guid}/delegation-actors")]
[Authorize]
public class ApplicationDelegationActorsController : ApiController
{
    private readonly ISender _sender;

    public ApplicationDelegationActorsController(ISender sender)
    {
        _sender = sender;
    }

    /// <summary>
    /// Every actor application other than this one, each with whether this application is open to
    /// it, plus every application it is still open to that can no longer act (<c>isActor</c>
    /// false), so that one can be closed.
    /// </summary>
    [HttpGet]
    [RequirePermission(PermissionCodes.Applications.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<DelegationActorDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDelegationActors(Guid applicationId, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GetDelegationActorsQuery(applicationId), cancellationToken);

        return result.Match(
            actors => Ok(actors),
            errors => Problem(errors));
    }

    /// <summary>
    /// Open this application to <paramref name="actorId"/>. 204 whether the pair is new or was
    /// already open. Refused with 400 <c>Application.DelegationActorInvalid</c> when the actor is
    /// this application, or is missing, inactive, deleted or without an active delegation key; and
    /// with 409 <c>Application.DelegationBlockedByReauthenticationWindow</c> while this application
    /// demands a recent sign-in.
    /// </summary>
    [HttpPut("{actorId:guid}")]
    [RequirePermission(PermissionCodes.Applications.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> OpenDelegation(Guid applicationId, Guid actorId, CancellationToken cancellationToken)
    {
        var command = new OpenApplicationDelegationCommand(applicationId, actorId)
        {
            OpenedBy = GetCurrentUserId()
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Close this application to <paramref name="actorId"/>. 204 for an existing application,
    /// whatever became of the actor, so a switch can always be turned off.
    /// </summary>
    [HttpDelete("{actorId:guid}")]
    [RequirePermission(PermissionCodes.Applications.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CloseDelegation(Guid applicationId, Guid actorId, CancellationToken cancellationToken)
    {
        var command = new CloseApplicationDelegationCommand(applicationId, actorId)
        {
            ClosedBy = GetCurrentUserId()
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Set the rate limit of this application's opening to <paramref name="actorId"/> (OI-309): how
    /// many requests the actor's server may send here for one person in one minute, from 1 to
    /// 100,000, or <c>null</c> for no limit. The actor's server reads it from each token it
    /// exchanges, so a change reaches it within the token's lifetime (5 minutes at most). 204 when
    /// stored or unchanged. Refused with 400 <c>Application.DelegationRequestLimitInvalid</c> out of
    /// range or when the body does not name the limit (never read as "no limit"); 400
    /// <c>Http.BadRequest</c> for an empty or malformed body; 415 <c>Http.UnsupportedMediaType</c>
    /// for a request without a JSON content type; and 409
    /// <c>Application.DelegationNotOpen</c> when this application is not open to the actor:
    /// setting a limit never opens a pair.
    /// </summary>
    [HttpPut("{actorId:guid}/request-limit")]
    [RequirePermission(PermissionCodes.Applications.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status415UnsupportedMediaType)]
    public async Task<IActionResult> SetRequestLimit(
        Guid applicationId,
        Guid actorId,
        [FromBody] SetDelegationRequestLimitRequest request,
        CancellationToken cancellationToken)
    {
        var command = new SetDelegationRequestLimitCommand(applicationId, actorId, request.RequestsPerMinutePerPerson)
        {
            ChangedBy = GetCurrentUserId(),
            IsLimitStated = request.IsRequestsPerMinutePerPersonStated
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }
}
