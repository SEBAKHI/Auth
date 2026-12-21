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
}
