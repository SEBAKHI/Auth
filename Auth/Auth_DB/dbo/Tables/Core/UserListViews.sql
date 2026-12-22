CREATE TABLE [dbo].[UserListViews]
(
    [Id] UNIQUEIDENTIFIER NOT NULL,
    [OwnerId] UNIQUEIDENTIFIER NULL,
    [Name] NVARCHAR(80) NOT NULL,
    [Query] NVARCHAR(1000) NOT NULL,
    [Layout] NVARCHAR(4000) NOT NULL,
    [IsShared] BIT NOT NULL,
    [CreatedAt] DATETIME2 NOT NULL,
    [ModifiedAt] DATETIME2 NULL,

    CONSTRAINT [PK_UserListViews] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_UserListViews_Users] FOREIGN KEY ([OwnerId]) REFERENCES [dbo].[Users]([Id]) ON DELETE CASCADE
);
GO

-- A saved view of the console's Users page: its filters and sort order (Query, as the page
-- writes them in its address) and its columns (Layout, JSON). The page leaves its search text
-- out: it is usually somebody's name or address, and would outlive their account here.
--
-- OwnerId is NULL only for a shared view whose owner's account was permanently deleted: the
-- purge in UserRepository deletes that person's own views and keeps the ones the team uses. The
-- cascade is for an API older than this table, after a rollback: its purge does not know the rows,
-- and without the cascade they would refuse every permanent deletion of their owner.
--
-- One name per owner. Filtered, so two views left without an owner may carry one name: without
-- the filter the second would stop the account deletion that leaves it.
CREATE UNIQUE NONCLUSTERED INDEX [UX_UserListViews_OwnerName]
ON [dbo].[UserListViews] ([OwnerId], [Name])
WHERE [OwnerId] IS NOT NULL;
GO
