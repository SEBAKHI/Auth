using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Access;

namespace Auth.Application.Common;

/// <summary>
/// Resolves a permission to everything that covers it, for the two reads that ask who can use it:
/// the permission's Users tab and the users page's permission filter.
/// </summary>
public static class PermissionCoverageReads
{
    /// <returns>Null when the permission does not exist.</returns>
    public static async Task<PermissionCoverage?> GetCoverageAsync(
        this IPermissionRepository permissionRepository,
        Guid permissionId,
        CancellationToken cancellationToken)
    {
        var permission = await permissionRepository.GetByIdAsync(permissionId, cancellationToken);
        if (permission is null)
        {
            return null;
        }

        var active = await permissionRepository.GetAllAsync(null, SortDirection.Asc, cancellationToken);
        return PermissionCoverage.Of(permission, active);
    }
}
