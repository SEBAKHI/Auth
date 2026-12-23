using Auth.Application.Common;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Access;
using Moq;

namespace Auth_API.Tests.Helpers;

/// <summary>What an administrator holds, and until when, as the grant guards read it.</summary>
internal static class Held
{
    /// <summary>The codes, each held without an end date.</summary>
    public static IReadOnlyList<HeldPermission> WithoutEnd(params string[] codes) =>
        codes.Select(code => new HeldPermission(code, null)).ToList();

    /// <summary>
    /// The guard over <paramref name="permissions"/>, whose read of grants answers whatever its read of
    /// codes does (<see cref="GrantsFollowCodes"/>).
    /// </summary>
    public static PermissionGrantGuard GrantGuard(Mock<IPermissionRepository> permissions)
    {
        permissions.GrantsFollowCodes();
        return new PermissionGrantGuard(permissions.Object);
    }

    /// <summary>
    /// Ties the two reads as the repository does, where the codes are those of the grants: a test that
    /// says which codes somebody holds has said they hold them without an end date.
    /// </summary>
    public static void GrantsFollowCodes(this Mock<IPermissionRepository> permissions) =>
        permissions
            .Setup(r => r.GetUserEffectiveGrantsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(async (Guid userId, CancellationToken cancellationToken) =>
                WithoutEnd([.. await permissions.Object.GetUserEffectivePermissionsAsync(userId, cancellationToken) ?? []]));
}
