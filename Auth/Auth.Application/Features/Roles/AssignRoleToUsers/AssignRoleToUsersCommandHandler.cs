using Auth.Application.Common;
using Auth.Application.Features.Users.AssignRole;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Roles.AssignRoleToUsers;

/// <summary>
/// Handler for assigning one role to several users: <see cref="AssignRoleCommand"/> once per user.
/// </summary>
public class AssignRoleToUsersCommandHandler : IRequestHandler<AssignRoleToUsersCommand, ErrorOr<BulkAssignmentResult>>
{
    private readonly IRoleRepository _roleRepository;
    private readonly IPermissionRepository _permissionRepository;
    private readonly PermissionGrantGuard _grantGuard;
    private readonly PlatformGrantProof _grantProof;
    private readonly ISender _sender;

    public AssignRoleToUsersCommandHandler(
        IRoleRepository roleRepository,
        IPermissionRepository permissionRepository,
        PermissionGrantGuard grantGuard,
        PlatformGrantProof grantProof,
        ISender sender)
    {
        _roleRepository = roleRepository;
        _permissionRepository = permissionRepository;
        _grantGuard = grantGuard;
        _grantProof = grantProof;
        _sender = sender;
    }

    public async Task<ErrorOr<BulkAssignmentResult>> Handle(
        AssignRoleToUsersCommand request,
        CancellationToken cancellationToken)
    {
        // One answer for the whole request when there is no role, not one per user.
        if (await _roleRepository.GetByIdAsync(request.RoleId, cancellationToken) is not { } role)
        {
            return RoleErrors.NotFound(request.RoleId);
        }

        // Nor one refusal per user when the administrator may not give it, or not for that long.
        var permissions = await _permissionRepository.GetRolePermissionsAsync(role.Id, cancellationToken);
        var canGrant = await _grantGuard.EnsureCanGrantAsync(
            request.AssignedBy,
            PermissionGrantGuard.CodesOf(permissions, insideApplication: role.ApplicationId is not null),
            request.ExpiresAt,
            cancellationToken);
        if (canGrant.IsError)
        {
            return canGrant.Errors;
        }

        // Nor when they have to prove who they are first.
        var proved = await _grantProof.EnsureProvedAsync(
            request.AssignedBy,
            request.ActorSessionId,
            atPlatformScope: role.ApplicationId is null,
            permissions,
            cancellationToken);
        if (proved.IsError)
        {
            return proved.Errors;
        }

        return await BulkAssignment.RunAsync(
            request.UserIds,
            userId => _sender.Send(
                new AssignRoleCommand(userId, request.RoleId, request.ExpiresAt)
                {
                    AssignedBy = request.AssignedBy,
                    ActorSessionId = request.ActorSessionId
                },
                // Not the request's token: see BulkAssignment.RunAsync.
                CancellationToken.None),
            cancellationToken);
    }
}
