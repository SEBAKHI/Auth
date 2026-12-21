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
    private readonly ISender _sender;

    public AssignRoleToUsersCommandHandler(IRoleRepository roleRepository, ISender sender)
    {
        _roleRepository = roleRepository;
        _sender = sender;
    }

    public async Task<ErrorOr<BulkAssignmentResult>> Handle(
        AssignRoleToUsersCommand request,
        CancellationToken cancellationToken)
    {
        // One answer for the whole request when there is no role, not one per user.
        if (await _roleRepository.GetByIdAsync(request.RoleId, cancellationToken) is null)
        {
            return RoleErrors.NotFound(request.RoleId);
        }

        return await BulkAssignment.RunAsync(
            request.UserIds,
            userId => _sender.Send(
                new AssignRoleCommand(userId, request.RoleId, request.ExpiresAt) { AssignedBy = request.AssignedBy },
                // Not the request's token: see BulkAssignment.RunAsync.
                CancellationToken.None),
            cancellationToken);
    }
}
