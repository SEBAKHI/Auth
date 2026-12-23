using Auth.Application.Common;
using Auth.Application.Features.Users.GrantUserPermission;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Permissions.GrantPermissionToUsers;

/// <summary>
/// Handler for granting one permission to several users: <see cref="GrantUserPermissionCommand"/>
/// once per user.
/// </summary>
public class GrantPermissionToUsersCommandHandler
    : IRequestHandler<GrantPermissionToUsersCommand, ErrorOr<BulkAssignmentResult>>
{
    private readonly IPermissionRepository _permissionRepository;
    private readonly PermissionGrantGuard _grantGuard;
    private readonly PlatformGrantProof _grantProof;
    private readonly ISender _sender;

    public GrantPermissionToUsersCommandHandler(
        IPermissionRepository permissionRepository,
        PermissionGrantGuard grantGuard,
        PlatformGrantProof grantProof,
        ISender sender)
    {
        _permissionRepository = permissionRepository;
        _grantGuard = grantGuard;
        _grantProof = grantProof;
        _sender = sender;
    }

    public async Task<ErrorOr<BulkAssignmentResult>> Handle(
        GrantPermissionToUsersCommand request,
        CancellationToken cancellationToken)
    {
        // One answer for the whole request when there is no permission, not one per user.
        if (await _permissionRepository.GetByIdAsync(request.PermissionId, cancellationToken) is not { } permission)
        {
            return PermissionErrors.NotFound(request.PermissionId);
        }

        // Nor one refusal per user when the administrator may not give it, or not for that long.
        var canGrant = await _grantGuard.EnsureCanGrantAsync(
            request.GrantedBy,
            PermissionGrantGuard.CodesOf([permission], insideApplication: permission.ApplicationId is not null),
            request.ExpiresAt,
            cancellationToken);
        if (canGrant.IsError)
        {
            return canGrant.Errors;
        }

        // Nor when they have to prove who they are first.
        var proved = await _grantProof.EnsureProvedAsync(
            request.GrantedBy,
            request.ActorSessionId,
            atPlatformScope: permission.ApplicationId is null,
            [permission],
            cancellationToken);
        if (proved.IsError)
        {
            return proved.Errors;
        }

        return await BulkAssignment.RunAsync(
            request.UserIds,
            userId => _sender.Send(
                new GrantUserPermissionCommand(userId, request.PermissionId, ExpiresAt: request.ExpiresAt)
                {
                    GrantedBy = request.GrantedBy,
                    ActorSessionId = request.ActorSessionId
                },
                // Not the request's token: see BulkAssignment.RunAsync.
                CancellationToken.None),
            cancellationToken);
    }
}
