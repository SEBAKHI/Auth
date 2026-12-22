-- Make the built-in "user-manager" role what its description says, once.
--
-- "Can manage users but not roles or permissions", and yet it held users:*, which covers
-- users:manage-roles and users:manage-permissions: whoever held the role could give any users:
-- permission to anybody. The seed that follows (18_PlatformPermissions.sql) grants the role its
-- codes one by one; this takes the wildcard away from a database that has it.
--
-- Runs once, and BEFORE that seed: users:purge arrives with this release, so a database without
-- its row has not been upgraded yet. After it, an operator who gives the role users:* again on
-- purpose keeps it. On a new database there is nothing to take.
--
-- sqlcmd-safe: pure ASCII, no BOM, QUOTED_IDENTIFIER ON, and its own GO at the end.
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;

IF NOT EXISTS (SELECT 1 FROM [dbo].[Permissions] WHERE [Code] = N'users:purge')
BEGIN
    DELETE rp
    FROM [dbo].[RolePermissions] rp
    INNER JOIN [dbo].[Roles] r ON r.[Id] = rp.[RoleId]
    INNER JOIN [dbo].[Permissions] p ON p.[Id] = rp.[PermissionId]
    WHERE r.[Code] = N'user-manager'
      AND r.[ApplicationId] IS NULL
      AND p.[Code] = N'users:*'
      AND p.[ApplicationId] IS NULL;

    PRINT 'Took users:* from the user-manager role (' + CAST(@@ROWCOUNT AS NVARCHAR(10)) + ')';
END
GO
