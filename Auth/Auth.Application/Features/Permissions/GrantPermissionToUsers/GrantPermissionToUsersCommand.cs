using Auth.Application.Common;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Permissions.GrantPermissionToUsers;

/// <summary>
/// Command to grant one permission directly to several users, from the permission's own page.
/// </summary>
public record GrantPermissionToUsersCommand(
    Guid PermissionId,
    IReadOnlyList<Guid> UserIds,
    DateTime? ExpiresAt = null) : IRequest<ErrorOr<BulkAssignmentResult>>
{
    /// <summary>
    /// The ID of the user granting the permission (for audit).
    /// </summary>
    public Guid GrantedBy { get; init; }

    /// <summary>
    /// The session the administrator's token belongs to: authority over the platform is given only
    /// after a recent proof of who they are (<see cref="Common.PlatformGrantProof"/>).
    /// </summary>
    public Guid? ActorSessionId { get; init; }
}
