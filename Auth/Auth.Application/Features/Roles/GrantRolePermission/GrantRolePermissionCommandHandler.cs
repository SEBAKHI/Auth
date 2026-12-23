using Auth.Domain.Events;
using Auth.Application.Common;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Roles.GrantRolePermission;

/// <summary>
/// Handler for adding a permission to a role.
/// </summary>
public class GrantRolePermissionCommandHandler
    : IRequestHandler<GrantRolePermissionCommand, ErrorOr<Success>>
{
    private readonly IRoleRepository _roleRepository;
    private readonly IPermissionRepository _permissionRepository;
    private readonly PermissionGrantGuard _grantGuard;
    private readonly PlatformGrantFactorGuard _factorGuard;
    private readonly PasswordOrAppGuard _passwordOrAppGuard;
    private readonly PlatformGrantProof _grantProof;
    private readonly IPublisher _publisher;
    private readonly ILogger<GrantRolePermissionCommandHandler> _logger;

    public GrantRolePermissionCommandHandler(
        IRoleRepository roleRepository,
        IPermissionRepository permissionRepository,
        PermissionGrantGuard grantGuard,
        PlatformGrantFactorGuard factorGuard,
        PasswordOrAppGuard passwordOrAppGuard,
        PlatformGrantProof grantProof,
        IPublisher publisher,
        ILogger<GrantRolePermissionCommandHandler> logger)
    {
        _roleRepository = roleRepository;
        _permissionRepository = permissionRepository;
        _grantGuard = grantGuard;
        _factorGuard = factorGuard;
        _passwordOrAppGuard = passwordOrAppGuard;
        _grantProof = grantProof;
        _publisher = publisher;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(
        GrantRolePermissionCommand request, CancellationToken cancellationToken)
    {
        var role = await _roleRepository.GetByIdAsync(request.RoleId, cancellationToken);
        if (role is null)
        {
            return RoleErrors.NotFound(request.RoleId);
        }

        var permission = await _permissionRepository.GetByIdAsync(
            request.PermissionId, cancellationToken);
        if (permission is null)
        {
            return PermissionErrors.NotFound(request.PermissionId);
        }

        if (!permission.IsActive)
        {
            // Retired codes stay in the table so their foreign keys hold, but
            // they open nothing. Granting one would look like an act and be
            // none.
            return PermissionErrors.PermissionInactive;
        }

        // A role holds only its own application's permissions. Checked before
        // the guard, so the answer to a mismatched request does not depend on
        // what the actor holds.
        var holdable = role.EnsureCanHold(permission);
        if (holdable.IsError)
        {
            _logger.LogWarning(
                "Refused adding {PermissionCode} to role {RoleId}: the permission belongs to another application",
                permission.Code.Value, request.RoleId);
            return holdable.Errors;
        }

        // The same rule the user-facing grant obeys, for the same reason: a role
        // is a bundle of permissions and assigning it hands them all over, so
        // stocking a role with what you do not hold is granting it by proxy.
        // An application's permission is authority inside that application, and
        // the user page asks applications:update for it (OI-223 R2); this path
        // asks the same, in the same read (D-225-1 (a)).
        IEnumerable<string> requestedCodes = permission.ApplicationId is null
            ? [permission.Code.Value]
            : [permission.Code.Value, PermissionCodes.Applications.Update];
        // With no end: the role keeps the permission after whoever added it has lost it.
        var canGrant = await _grantGuard.EnsureCanGrantAsync(
            request.GrantedBy, requestedCodes, grantEndsAt: null, cancellationToken);
        if (canGrant.IsError)
        {
            _logger.LogWarning(
                "Blocked adding {PermissionCode} to role {RoleId}: actor {GrantedBy} does not hold it",
                permission.Code.Value, request.RoleId, request.GrantedBy);
            return canGrant.Errors;
        }

        var existing = await _permissionRepository.GetRolePermissionsAsync(
            request.RoleId, cancellationToken);
        if (existing.Any(p => p.Id == request.PermissionId))
        {
            return PermissionErrors.PermissionAlreadyGranted;
        }

        // Every holder of the role receives what it gains: while platform
        // administrators must use two-step verification, a platform role gains a
        // permission only when each account holding it has its factor.
        var holdersReady = await _factorGuard.EnsureRoleHoldersMayReceiveAsync(role, permission, cancellationToken);
        if (holdersReady.IsError)
        {
            return holdersReady.Errors;
        }

        // Whether or not they must: never through an account its mailbox alone would open.
        var protectedHolders = await _passwordOrAppGuard.EnsureRoleHoldersMayReceiveAsync(role, permission, cancellationToken);
        if (protectedHolders.IsError)
        {
            return protectedHolders.Errors;
        }

        // Last of the checks: whoever gives authority over the platform has just proved who they are.
        // Before it, so nobody is asked to only to be refused; after it, only the write.
        var proved = await _grantProof.EnsureProvedAsync(
            request.GrantedBy, request.ActorSessionId, atPlatformScope: role.ApplicationId is null, [permission], cancellationToken);
        if (proved.IsError)
        {
            return proved.Errors;
        }

        await _permissionRepository.GrantToRoleAsync(
            RolePermission.Create(request.RoleId, request.PermissionId, request.GrantedBy),
            cancellationToken);

        _logger.LogInformation(
            "Permission {PermissionCode} added to role {RoleId} ({RoleName}) by {GrantedBy}",
            permission.Code.Value, role.Id, role.Name, request.GrantedBy);

        // Wider than a direct grant: it reaches everyone holding the role, now
        // and in future, without another action being taken.
        await _publisher.Publish(
            new RolePermissionGrantedEvent(
                request.RoleId,
                role.Name,
                request.PermissionId,
                permission.Code.Value,
                request.GrantedBy),
            cancellationToken);

        return Result.Success;
    }
}
