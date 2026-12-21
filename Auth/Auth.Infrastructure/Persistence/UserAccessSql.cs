namespace Auth.Infrastructure.Persistence;

/// <summary>
/// The one definition of each way a person holds a role, can use a permission, or belongs to an
/// application, as predicates on a <c>Users</c> row.
/// </summary>
/// <remarks>
/// The users page filters by the same facts that a role's, a permission's and an application's own
/// Users tab list. Written twice, the two would drift apart and nothing would fail: an
/// administrator would filter by a role and count different people than the role's page shows.
/// <para>
/// The <c>user</c> argument of every method is a repository-owned alias, never client input.
/// </para>
/// </remarks>
internal static class UserAccessSql
{
    private static string Live(string alias) =>
        $"{alias}.[IsActive] = 1 AND ({alias}.[ExpiresAt] IS NULL OR {alias}.[ExpiresAt] > GETUTCDATE())";

    /// <summary>
    /// Two scopes are the same, null (the platform) included. A plain <c>=</c> is unknown when
    /// either side is null, which would drop exactly the platform's rows.
    /// </summary>
    private static string SameScope(string left, string right) =>
        $"EXISTS (SELECT {left} INTERSECT SELECT {right})";

    // ── A role: @RoleId ─────────────────────────────────────────────────────

    public static string HoldsRoleDirectly(string user) => $@"EXISTS (
                    SELECT 1 FROM [dbo].[UserRoles] ur
                    WHERE ur.[UserId] = {user}.[Id]
                      AND ur.[RoleId] = @RoleId
                      AND {Live("ur")})";

    public static string HoldsRoleThroughOrganization(string user) => $@"EXISTS (
                    SELECT 1 FROM [dbo].[OrganizationUserRoles] our
                    WHERE our.[UserId] = {user}.[Id]
                      AND our.[RoleId] = @RoleId
                      AND {Live("our")})";

    /// <summary>
    /// Holds <c>@WithoutRoleId</c> by a direct assignment at the role's own scope: the row
    /// AssignRoleCommandHandler would find and refuse as already assigned.
    /// </summary>
    public static string HoldsRoleAtItsOwnScope(string user) => $@"EXISTS (
                    SELECT 1 FROM [dbo].[UserRoles] ur
                    INNER JOIN [dbo].[Roles] r ON r.[Id] = ur.[RoleId]
                    WHERE ur.[UserId] = {user}.[Id]
                      AND ur.[RoleId] = @WithoutRoleId
                      AND {SameScope("ur.[ApplicationId]", "r.[ApplicationId]")}
                      AND {Live("ur")})";

    // ── A permission: @PermissionId, @PermissionApplicationId, @WildcardIds, @MembershipIds
    //    (PermissionCoverage)

    /// <summary>
    /// The permission's own row counts at any scope, as it always did on the permission's page; a
    /// wildcard counts only where <paramref name="wildcardCondition"/> says it reaches.
    /// </summary>
    private static string Covers(string permissionId, string wildcardCondition) =>
        $"({permissionId} = @PermissionId OR ({permissionId} IN @WildcardIds AND {wildcardCondition}))";

    /// <summary>
    /// Every grant that lets anyone use the permission, one row each: the person
    /// (<c>UserId</c>), how it reaches them (<c>Via</c>: direct, organization or role), the role
    /// that carries it, if one does (<c>RoleId</c>), and the permission row it is a grant of
    /// (<c>PermissionId</c>), which is a wildcard's when that is what covers it.
    /// </summary>
    /// <remarks>
    /// Read from the grants to the people, not asked of each person: few accounts hold a given
    /// permission and there may be many thousands to ask.
    /// <para>
    /// The third branch mirrors GetMembershipPermissionCodesAsync: a membership yields <c>org:</c>
    /// codes only, which <c>@MembershipIds</c> already is. In the fourth, a wildcard counts on the
    /// platform only on an assignment without an application, the rule of
    /// GetUserEffectivePermissionsAsync.
    /// </para>
    /// </remarks>
    public static string PermissionGrants { get; } = $@"
                SELECT up.[UserId], 'direct' AS [Via], CAST(NULL AS UNIQUEIDENTIFIER) AS [RoleId], up.[PermissionId]
                FROM [dbo].[UserPermissions] up
                WHERE {Covers("up.[PermissionId]", SameScope("up.[ApplicationId]", "@PermissionApplicationId"))}
                  AND {Live("up")}
                UNION ALL
                SELECT oup.[UserId], 'organization', NULL, oup.[PermissionId]
                FROM [dbo].[OrganizationUserPermissions] oup
                WHERE {Covers("oup.[PermissionId]", SameScope("oup.[ApplicationId]", "@PermissionApplicationId"))}
                  AND {Live("oup")}
                UNION ALL
                SELECT ou.[UserId], 'organization', NULL, rp.[PermissionId]
                FROM [dbo].[RolePermissions] rp
                INNER JOIN [dbo].[OrganizationUsers] ou ON ou.[RoleId] = rp.[RoleId]
                INNER JOIN [dbo].[Organizations] o ON o.[Id] = ou.[OrganizationId] AND o.[IsActive] = 1
                WHERE rp.[PermissionId] IN @MembershipIds
                  AND {Live("ou")}
                UNION ALL
                SELECT ur.[UserId], 'role', rp.[RoleId], rp.[PermissionId]
                FROM [dbo].[RolePermissions] rp
                INNER JOIN [dbo].[Roles] r ON r.[Id] = rp.[RoleId]
                INNER JOIN [dbo].[UserRoles] ur ON ur.[RoleId] = rp.[RoleId]
                WHERE {Covers("rp.[PermissionId]", $@"r.[IsActive] = 1
                        AND {SameScope("r.[ApplicationId]", "@PermissionApplicationId")}
                        AND (@PermissionApplicationId IS NOT NULL OR ur.[ApplicationId] IS NULL)")}
                  AND {Live("ur")}
                UNION ALL
                SELECT our.[UserId], 'role', rp.[RoleId], rp.[PermissionId]
                FROM [dbo].[RolePermissions] rp
                INNER JOIN [dbo].[OrganizationUserRoles] our ON our.[RoleId] = rp.[RoleId]
                WHERE {Covers("rp.[PermissionId]", SameScope("our.[ApplicationId]", "@PermissionApplicationId"))}
                  AND {Live("our")}";

    public static string CanUsePermission(string user) =>
        $"{user}.[Id] IN (SELECT g.[UserId] FROM ({PermissionGrants}) g)";

    /// <summary><see cref="HoldsRoleAtItsOwnScope"/> for <c>@WithoutPermissionId</c> granted directly.</summary>
    public static string HasPermissionAtItsOwnScope(string user) => $@"EXISTS (
                    SELECT 1 FROM [dbo].[UserPermissions] up
                    INNER JOIN [dbo].[Permissions] p ON p.[Id] = up.[PermissionId]
                    WHERE up.[UserId] = {user}.[Id]
                      AND up.[PermissionId] = @WithoutPermissionId
                      AND {SameScope("up.[ApplicationId]", "p.[ApplicationId]")}
                      AND {Live("up")})";

    // ── An application: @ApplicationId ──────────────────────────────────────

    public static string IsInvitedToApplication(string user) => $@"EXISTS (
                        SELECT 1 FROM [dbo].[ApplicationUserAccess] aua
                        WHERE aua.[UserId] = {user}.[Id]
                          AND aua.[ApplicationId] = @ApplicationId
                          AND aua.[RevokedAt] IS NULL
                          AND {Live("aua")})";

    public static string HoldsApplicationRoleDirectly(string user) => $@"EXISTS (
                        SELECT 1 FROM [dbo].[UserRoles] ur
                        WHERE ur.[UserId] = {user}.[Id]
                          AND ur.[ApplicationId] = @ApplicationId
                          AND {Live("ur")})";

    public static string HoldsApplicationRoleThroughOrganization(string user) => $@"EXISTS (
                        SELECT 1 FROM [dbo].[OrganizationUserRoles] our
                        WHERE our.[UserId] = {user}.[Id]
                          AND our.[ApplicationId] = @ApplicationId
                          AND {Live("our")})";

    /// <summary>
    /// Signed in to the application at least once. Sessions are never deleted, only ended, so an
    /// ended one still answers.
    /// </summary>
    public static string HasSignedInToApplication(string user) => $@"EXISTS (
                        SELECT 1 FROM [dbo].[UserSessions] us
                        WHERE us.[UserId] = {user}.[Id]
                          AND us.[ApplicationId] = @ApplicationId)";

    // ── An organization: @OrganizationId ────────────────────────────────────

    public static string IsMemberOfOrganization(string user) => $@"EXISTS (
                        SELECT 1 FROM [dbo].[OrganizationUsers] ou
                        WHERE ou.[UserId] = {user}.[Id]
                          AND ou.[OrganizationId] = @OrganizationId
                          AND {Live("ou")})";
}
