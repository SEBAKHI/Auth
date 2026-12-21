using Auth.Application.Common;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Roles.AssignRoleToUsers;

/// <summary>
/// Command to assign one role to several users, from the role's own page.
/// </summary>
public record AssignRoleToUsersCommand(
    Guid RoleId,
    IReadOnlyList<Guid> UserIds,
    DateTime? ExpiresAt = null) : IRequest<ErrorOr<BulkAssignmentResult>>
{
    /// <summary>
    /// The ID of the user assigning the role (for audit).
    /// </summary>
    public Guid AssignedBy { get; init; }

    /// <summary>
    /// The session the administrator's token belongs to: authority over the platform is given only
    /// after a recent proof of who they are (<see cref="Common.PlatformGrantProof"/>).
    /// </summary>
    public Guid? ActorSessionId { get; init; }
}
