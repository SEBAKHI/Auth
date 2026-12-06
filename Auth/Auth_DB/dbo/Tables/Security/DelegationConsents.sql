-- A person's agreement that an application which acts for its users in other applications (an
-- actor application: it holds a delegation key, OAuth token exchange) may act for them (OI-293 P5).
-- One row per person, actor application and program address: RedirectOrigin is the origin
-- (scheme, host, and port when not the default) of the redirect URI the program signed the person
-- in through, so a second program registered on the same application is asked again. Written when
-- the person agrees on the consent page, from the stored sign-in request and the single sign-on
-- session, never from a value the page sends. A row covers every application opened to the actor,
-- now or later, with all of the person's own permissions there. Nothing withdraws it yet; the
-- user purge deletes a person's rows before the Users row.
--
-- The key leads with UserId: the purge's delete by UserId, the check of FK_DelegationConsents_Users
-- when a Users row is deleted, and the token exchange's lookup for any program address of one
-- person and actor all seek its prefix, so no other index is needed. 632 bytes, under the 900-byte
-- key limit. RedirectOrigin is compared byte for byte (BIN2): it is written in lower case. No ON
-- DELETE CASCADE: applications are soft-deleted.
CREATE TABLE [dbo].[DelegationConsents]
(
    [UserId] UNIQUEIDENTIFIER NOT NULL,
    [ApplicationId] UNIQUEIDENTIFIER NOT NULL,
    [RedirectOrigin] NVARCHAR(300) COLLATE Latin1_General_100_BIN2 NOT NULL,
    [GrantedAt] DATETIME2 NOT NULL,

    CONSTRAINT [PK_DelegationConsents] PRIMARY KEY CLUSTERED ([UserId], [ApplicationId], [RedirectOrigin]),
    CONSTRAINT [FK_DelegationConsents_Users] FOREIGN KEY ([UserId])
        REFERENCES [dbo].[Users]([Id]),
    CONSTRAINT [FK_DelegationConsents_Applications] FOREIGN KEY ([ApplicationId])
        REFERENCES [dbo].[Applications]([Id])
);
GO
