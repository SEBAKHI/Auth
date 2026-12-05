using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;

namespace Auth.Application.Common;

/// <summary>
/// The one rule for a role that an application's settings hand out with no guard of their own:
/// the organization creator role and the default role for new members (OI-293 P3). Asked when an
/// administrator saves the setting, and again every time the setting is used.
/// </summary>
/// <remarks>
/// <para>
/// The role must belong to the application, be active and carry at least one active permission.
/// A platform role (no application) never passes, and an application's role can hold only that
/// application's permissions (<c>Role.EnsureCanHold</c>), so a role that passes never carries
/// platform authority.
/// </para>
/// <para>
/// Re-checked at use because neither setting is a foreign key and roles change after a save: a
/// role deactivated, emptied, deleted or moved to another application is given to nobody. An
/// empty role is refused too: it would hand out nothing, and for the creator role it would
/// yield no <c>org_perm</c> pair and so no <c>org_id</c>.
/// </para>
/// </remarks>
public class ApplicationRoleUsabilityCheck
{
    private readonly IRoleRepository _roleRepository;
    private readonly IPermissionRepository _permissionRepository;

    public ApplicationRoleUsabilityCheck(
        IRoleRepository roleRepository,
        IPermissionRepository permissionRepository)
    {
        _roleRepository = roleRepository;
        _permissionRepository = permissionRepository;
    }

    /// <summary>
    /// Returns the role and its active permission codes when the role belongs to the
    /// application, is active and carries at least one active permission.
    /// </summary>
    /// <returns>The role with its codes, never empty; null when the role cannot be used.</returns>
    public async Task<UsableApplicationRole?> GetUsableRoleAsync(
        Guid applicationId,
        Guid? roleId,
        CancellationToken cancellationToken)
    {
        if (roleId is not Guid id || id == Guid.Empty)
        {
            return null;
        }

        var role = await _roleRepository.GetByIdAsync(id, cancellationToken);
        if (role is null || !role.IsActive || role.ApplicationId != applicationId)
        {
            return null;
        }

        var permissions = await _permissionRepository.GetRolePermissionsAsync(id, cancellationToken);
        var codes = permissions.Select(permission => permission.Code.Value).ToList();

        return codes.Count > 0 ? new UsableApplicationRole(role, codes) : null;
    }

    /// <summary>
    /// Returns the role's active permission codes when the role belongs to the application, is
    /// active and carries at least one active permission.
    /// </summary>
    /// <returns>The codes, never empty; null when the role cannot be used.</returns>
    public async Task<IReadOnlyList<string>?> GetUsableCodesAsync(
        Guid applicationId,
        Guid? roleId,
        CancellationToken cancellationToken) =>
        (await GetUsableRoleAsync(applicationId, roleId, cancellationToken))?.PermissionCodes;
}

/// <summary>A role that passed <see cref="ApplicationRoleUsabilityCheck"/>, with its active permission codes.</summary>
/// <param name="Role">The role, read when it was checked.</param>
/// <param name="PermissionCodes">Its active permission codes, never empty.</param>
public sealed record UsableApplicationRole(Role Role, IReadOnlyList<string> PermissionCodes);
