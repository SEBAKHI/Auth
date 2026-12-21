using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.GrantUserPermission;

/// <summary>
/// Command to grant a direct permission to a user.
/// </summary>
public record GrantUserPermissionCommand(
    Guid UserId,
    Guid PermissionId,
    Guid? ApplicationId = null,
    DateTime? ExpiresAt = null) : IRequest<ErrorOr<bool>>
{
    /// <summary>
    /// The ID of the user granting this permission (for audit).
    /// </summary>
    public Guid GrantedBy { get; init; }

    /// <summary>
    /// The session the administrator's token belongs to: authority over the platform is given only
    /// after a recent proof of who they are (<see cref="Common.PlatformGrantProof"/>).
    /// </summary>
    public Guid? ActorSessionId { get; init; }
}
