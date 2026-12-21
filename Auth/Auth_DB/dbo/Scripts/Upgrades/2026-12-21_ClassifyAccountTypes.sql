-- Sort the accounts of an EXISTING database into the team (AccountType 1) and the people who use
-- the applications (2), once.
--
-- The column arrives as 2 on every row. The team is every account an administrator created in the
-- console, and every account that holds a permission on the platform, however it was created. An
-- account that signed up, accepted an invitation or came from Google or Apple recorded no creator
-- (the empty id) and stays 2.
--
-- A platform role alone is not enough: the seeded "user" role carries no permission, and a
-- database that gave it to everybody would put everybody in the team.
--
-- Runs once: it does nothing when any account is in the team already, so it never undoes what an
-- administrator moved by hand. On a fresh database it classifies the two seeded accounts.
--
-- sqlcmd-safe: pure ASCII, no BOM, QUOTED_IDENTIFIER ON, and its own GO at the end.
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;

IF NOT EXISTS (SELECT 1 FROM [dbo].[Users] WHERE [AccountType] = 1)
BEGIN
    UPDATE u
    SET [AccountType] = 1
    FROM [dbo].[Users] u
    WHERE u.[CreatedBy] <> '00000000-0000-0000-0000-000000000000'
       OR EXISTS (
            SELECT 1
            FROM [dbo].[UserRoles] ur
            INNER JOIN [dbo].[Roles] r ON r.[Id] = ur.[RoleId]
            INNER JOIN [dbo].[RolePermissions] rp ON rp.[RoleId] = r.[Id]
            INNER JOIN [dbo].[Permissions] p ON p.[Id] = rp.[PermissionId]
            WHERE ur.[UserId] = u.[Id]
              AND ur.[ApplicationId] IS NULL
              AND r.[ApplicationId] IS NULL
              AND ur.[IsActive] = 1
              AND r.[IsActive] = 1
              AND p.[IsActive] = 1
              AND (ur.[ExpiresAt] IS NULL OR ur.[ExpiresAt] > GETUTCDATE()))
       OR EXISTS (
            SELECT 1
            FROM [dbo].[UserPermissions] up
            INNER JOIN [dbo].[Permissions] p ON p.[Id] = up.[PermissionId]
            WHERE up.[UserId] = u.[Id]
              AND up.[ApplicationId] IS NULL
              AND up.[IsActive] = 1
              AND p.[IsActive] = 1
              AND (up.[ExpiresAt] IS NULL OR up.[ExpiresAt] > GETUTCDATE()));

    PRINT 'Accounts sorted into the team and the people who use the applications';
END
GO
