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
    private readonly ISender _sender;

    public GrantPermissionToUsersCommandHandler(IPermissionRepository permissionRepository, ISender sender)
    {
        _permissionRepository = permissionRepository;
        _sender = sender;
    }

    public async Task<ErrorOr<BulkAssignmentResult>> Handle(
        GrantPermissionToUsersCommand request,
        CancellationToken cancellationToken)
    {
        // One answer for the whole request when there is no permission, not one per user.
        if (await _permissionRepository.GetByIdAsync(request.PermissionId, cancellationToken) is null)
        {
            return PermissionErrors.NotFound(request.PermissionId);
        }

        return await BulkAssignment.RunAsync(
            request.UserIds,
            userId => _sender.Send(
                new GrantUserPermissionCommand(userId, request.PermissionId, ExpiresAt: request.ExpiresAt)
                {
                    GrantedBy = request.GrantedBy
                },
                // Not the request's token: see BulkAssignment.RunAsync.
                CancellationToken.None),
            cancellationToken);
    }
}
