-- Who received an application's default role for new members (OI-293 P3,
-- Applications.DefaultMemberRoleId). One row per application and person, written the first time
-- the person entered the application while it was open to everyone with a usable default role,
-- whether the role was assigned then or the person already held it. Never deleted by the grant:
-- a person with a row receives nothing more, so an administrator who removes the role from them
-- is not undone at their next entry, and a later change of the default role reaches only the
-- people who never received the earlier one.
--
-- RoleId is the role given, for the record, and deliberately NOT a foreign key: roles are
-- hard-deleted, and a key would turn that delete into an error. No ON DELETE CASCADE:
-- applications are soft-deleted, and the user purge deletes a person's rows before the Users row.
CREATE TABLE [dbo].[ApplicationDefaultRoleGrants]
(
    [ApplicationId] UNIQUEIDENTIFIER NOT NULL,
    [UserId] UNIQUEIDENTIFIER NOT NULL,
    [RoleId] UNIQUEIDENTIFIER NOT NULL,
    [GrantedAt] DATETIME2 NOT NULL,

    CONSTRAINT [PK_ApplicationDefaultRoleGrants] PRIMARY KEY CLUSTERED ([ApplicationId], [UserId]),
    CONSTRAINT [FK_ApplicationDefaultRoleGrants_Applications] FOREIGN KEY ([ApplicationId])
        REFERENCES [dbo].[Applications]([Id]),
    CONSTRAINT [FK_ApplicationDefaultRoleGrants_Users] FOREIGN KEY ([UserId])
        REFERENCES [dbo].[Users]([Id])
);
GO
