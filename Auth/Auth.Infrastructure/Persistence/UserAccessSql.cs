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
                    SELECT 1 FROM ({OrganizationRoleHoldings}) h
                    WHERE h.[UserId] = {user}.[Id])";

    /// <summary>
    /// Everyone holding the role inside an organization, with the organization: as an application
    /// role there, or as the role of the membership itself. The second is the only way
    /// <c>org-owner</c> and its siblings are held, and without it their page says nobody has them.
    /// </summary>
    public static string OrganizationRoleHoldings { get; } = $@"
                    SELECT our.[UserId], our.[OrganizationId]
                    FROM [dbo].[OrganizationUserRoles] our
                    WHERE our.[RoleId] = @RoleId
                      AND {Live("our")}
                    UNION ALL
                    SELECT ou.[UserId], ou.[OrganizationId]
                    FROM [dbo].[OrganizationUsers] ou
                    WHERE ou.[RoleId] = @RoleId
                      AND {Live("ou")}";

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
    /// that carries it, if one does (<c>RoleId</c>), the permission row it is a grant of
    /// (<c>PermissionId</c>), which is a wildcard's when that is what covers it, and the
    /// application it works inside (<c>ApplicationId</c>, null for the platform).
    /// </summary>
    /// <remarks>
    /// Read from the grants to the people, not asked of each person: few accounts hold a given
    /// permission and there may be many thousands to ask.
    /// <para>
    /// Each branch counts what the read that resolves authority counts, and nothing it would not:
    /// </para>
    /// <list type="bullet">
    /// <item>Direct, and through a role: both overloads of GetUserEffectivePermissionsAsync. A
    /// role yields its application's authority, or the platform's when it has none and is assigned
    /// without one; a platform role assigned inside an application yields nothing.</item>
    /// <item>Granted or assigned inside an organization: only while the membership, the
    /// organization and its subscription to the application are live
    /// (<see cref="OrganizationRepository.LiveOrganizationRoleJoinsSql"/>).</item>
    /// <item>By the role of a membership: GetMembershipPermissionCodesAsync, which yields
    /// <c>org:</c> codes only; <c>@MembershipIds</c> already is.</item>
    /// </list>
    /// </remarks>
    public static string PermissionGrants { get; } = $@"
                SELECT up.[UserId], 'direct' AS [Via], CAST(NULL AS UNIQUEIDENTIFIER) AS [RoleId], up.[PermissionId], up.[ApplicationId]
                FROM [dbo].[UserPermissions] up
                WHERE {Covers("up.[PermissionId]", SameScope("up.[ApplicationId]", "@PermissionApplicationId"))}
                  AND {Live("up")}
                UNION ALL
                SELECT oup.[UserId], 'organization', NULL, oup.[PermissionId], oup.[ApplicationId]
                FROM [dbo].[OrganizationUserPermissions] oup{OrganizationRepository.LiveOrganizationRoleJoinsSql.Replace("our.", "oup.")}
                WHERE {Covers("oup.[PermissionId]", SameScope("oup.[ApplicationId]", "@PermissionApplicationId"))}
                  AND {Live("oup")}
                UNION ALL
                SELECT ou.[UserId], 'organization', NULL, rp.[PermissionId], NULL
                FROM [dbo].[RolePermissions] rp
                INNER JOIN [dbo].[OrganizationUsers] ou ON ou.[RoleId] = rp.[RoleId]
                INNER JOIN [dbo].[Organizations] o ON o.[Id] = ou.[OrganizationId] AND o.[IsActive] = 1
                WHERE rp.[PermissionId] IN @MembershipIds
                  AND {Live("ou")}
                UNION ALL
                SELECT ur.[UserId], 'role', rp.[RoleId], rp.[PermissionId], r.[ApplicationId]
                FROM [dbo].[RolePermissions] rp
                INNER JOIN [dbo].[Roles] r ON r.[Id] = rp.[RoleId]
                INNER JOIN [dbo].[UserRoles] ur ON ur.[RoleId] = rp.[RoleId]
                WHERE {Covers("rp.[PermissionId]", SameScope("r.[ApplicationId]", "@PermissionApplicationId"))}
                  AND r.[IsActive] = 1
                  AND (r.[ApplicationId] IS NOT NULL OR ur.[ApplicationId] IS NULL)
                  AND {Live("ur")}
                UNION ALL
                SELECT our.[UserId], 'role', rp.[RoleId], rp.[PermissionId], our.[ApplicationId]
                FROM [dbo].[RolePermissions] rp
                INNER JOIN [dbo].[OrganizationUserRoles] our ON our.[RoleId] = rp.[RoleId]{OrganizationRepository.LiveOrganizationRoleJoinsSql}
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

    // ── Authority over the platform ─────────────────────────────────────────

    /// <summary>The platform's active roles that carry an active permission: <c>@PlatformAuthorityRoleIds</c>.</summary>
    /// <remarks>
    /// A read of its own, before the list's. A role may be held by a handful or by everybody, and
    /// only the roles themselves tell SQL Server which: joined inside the list, it reads every
    /// assignment there is.
    /// </remarks>
    public const string RolesWithPlatformAuthority = @"
            SELECT r.[Id]
            FROM [dbo].[Roles] r
            WHERE r.[ApplicationId] IS NULL
              AND r.[IsActive] = 1
              AND EXISTS (
                SELECT 1 FROM [dbo].[RolePermissions] rp
                INNER JOIN [dbo].[Permissions] p ON p.[Id] = rp.[PermissionId]
                WHERE rp.[RoleId] = r.[Id] AND p.[IsActive] = 1)";

    /// <summary>
    /// Everyone who holds at least one permission on the platform now: what
    /// GetUserEffectivePermissionsAsync answers without an application, asked of everybody at once.
    /// The grant, the assignment and the role (<see cref="RolesWithPlatformAuthority"/>) are outside
    /// every application, live, and the permission is active.
    /// </summary>
    /// <remarks>Read from the grants to the people, as <see cref="PermissionGrants"/> is.</remarks>
    public static string PlatformAuthorityHolders { get; } = $@"
                    SELECT ur.[UserId]
                    FROM [dbo].[UserRoles] ur
                    WHERE ur.[RoleId] IN @PlatformAuthorityRoleIds
                      AND ur.[ApplicationId] IS NULL
                      AND {Live("ur")}
                    UNION ALL
                    SELECT up.[UserId]
                    FROM [dbo].[UserPermissions] up
                    INNER JOIN [dbo].[Permissions] p ON p.[Id] = up.[PermissionId]
                    WHERE up.[ApplicationId] IS NULL
                      AND p.[IsActive] = 1
                      AND {Live("up")}";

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
