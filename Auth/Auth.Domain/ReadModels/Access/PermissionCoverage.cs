using Auth.Domain.Entities;

namespace Auth.Domain.ReadModels.Access;

/// <summary>
/// Which stored permission rows let a person use one permission: the permission itself, and every
/// wildcard whose code covers it.
/// </summary>
/// <remarks>
/// <para>
/// "Who has users:read?" asked of the exact row alone leaves out the holders of <c>*</c> and
/// <c>users:*</c>, who can use it and are the people an administrator most needs to see. The
/// matching is <see cref="ValueObjects.PermissionCode.Matches"/>, the rule every permission check
/// uses, so the list and the check cannot disagree.
/// </para>
/// <para>
/// A wildcard counts only at the permission's own scope (<see cref="ApplicationId"/>, null for the
/// platform): <c>*</c> granted inside one application opens nothing on the platform.
/// </para>
/// </remarks>
public sealed record PermissionCoverage
{
    /// <summary>The prefix an organization membership's authority is limited to.</summary>
    private const string OrganizationCodePrefix = "org:";

    private PermissionCoverage(
        Guid permissionId,
        Guid? applicationId,
        IReadOnlyList<Guid> wildcardIds,
        IReadOnlyList<Guid> membershipIds)
    {
        PermissionId = permissionId;
        ApplicationId = applicationId;
        WildcardIds = wildcardIds;
        MembershipIds = membershipIds;
    }

    public Guid PermissionId { get; }

    /// <summary>The application the permission belongs to; null for the platform's own.</summary>
    public Guid? ApplicationId { get; }

    /// <summary>The active wildcards that cover the permission, without the permission itself.</summary>
    public IReadOnlyList<Guid> WildcardIds { get; }

    /// <summary>
    /// The rows that count when an organization membership's role carries them: a membership yields
    /// <c>org:</c> codes and nothing else, so <c>*</c> on such a role covers nothing.
    /// </summary>
    public IReadOnlyList<Guid> MembershipIds { get; }

    /// <param name="permission">The permission asked about.</param>
    /// <param name="activePermissions">Every active permission; the covering wildcards are picked from it.</param>
    public static PermissionCoverage Of(Permission permission, IEnumerable<Permission> activePermissions)
    {
        var wildcards = activePermissions
            .Where(candidate => candidate.Code.IsWildcard
                && candidate.Id != permission.Id
                && candidate.Code.Matches(permission.Code.Value))
            .ToList();

        var membership = wildcards
            .Append(permission)
            .Where(candidate => candidate.Code.Value.StartsWith(OrganizationCodePrefix, StringComparison.OrdinalIgnoreCase))
            .Select(candidate => candidate.Id)
            .ToList();

        return new PermissionCoverage(
            permission.Id,
            permission.ApplicationId,
            wildcards.Select(wildcard => wildcard.Id).ToList(),
            membership);
    }
}
