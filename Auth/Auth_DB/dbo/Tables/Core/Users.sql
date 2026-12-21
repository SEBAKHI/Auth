CREATE TABLE [dbo].[Users]
(
    [Id] UNIQUEIDENTIFIER NOT NULL CONSTRAINT [DF_Users_Id] DEFAULT NEWID(),
    -- The full e-mail address for every row the application has written since
    -- the verify-first registration work; rows written before it, and the two
    -- seeded accounts in Script.PostDeployment.sql, hold the local part (the
    -- text before '@'), which is why two people at different domains could
    -- collide on UQ_Users_Username below. Sized like [Email] so the address
    -- always fits. No backfill: every reader tolerates both shapes (LIKE in
    -- the search, equality against the stored value in the purge).
    [Username] NVARCHAR(255) NOT NULL,
    [Email] NVARCHAR(255) NOT NULL,
    [NormalizedEmail] NVARCHAR(255) NOT NULL,
    [PasswordHash] NVARCHAR(500) NULL,
    [FirstName] NVARCHAR(100) NULL,
    [LastName] NVARCHAR(100) NULL,
    [FullName] AS (ISNULL([FirstName], N'') + N' ' + ISNULL([LastName], N'')) PERSISTED NOT NULL,
    [PhoneNumber] NVARCHAR(500) NULL,
    [ProfileImageUrl] NVARCHAR(500) NULL,
    [PreferredLanguage] NVARCHAR(10) NOT NULL CONSTRAINT [DF_Users_PreferredLanguage] DEFAULT N'en',
    [TimeZone] NVARCHAR(50) NOT NULL CONSTRAINT [DF_Users_TimeZone] DEFAULT N'UTC',
    [Theme] NVARCHAR(10) NOT NULL CONSTRAINT [DF_Users_Theme] DEFAULT N'system',
    [IsEmailConfirmed] BIT NOT NULL CONSTRAINT [DF_Users_IsEmailConfirmed] DEFAULT 0,
    [IsPhoneConfirmed] BIT NOT NULL CONSTRAINT [DF_Users_IsPhoneConfirmed] DEFAULT 0,
    [IsTwoFactorEnabled] BIT NOT NULL CONSTRAINT [DF_Users_IsTwoFactorEnabled] DEFAULT 0,
    [Status] TINYINT NOT NULL CONSTRAINT [DF_Users_Status] DEFAULT 1,
    [FailedLoginAttempts] INT NOT NULL CONSTRAINT [DF_Users_FailedLoginAttempts] DEFAULT 0,
    [LockoutEndUtc] DATETIME2 NULL,
    [LastLoginUtc] DATETIME2 NULL,
    [LastLoginIp] NVARCHAR(45) NULL,
    [LastPasswordChangeUtc] DATETIME2 NULL,
    [MustChangePassword] BIT NOT NULL CONSTRAINT [DF_Users_MustChangePassword] DEFAULT 0,
    [PasswordExpiresUtc] DATETIME2 NULL,
    [SecurityStamp] NVARCHAR(100) NOT NULL CONSTRAINT [DF_Users_SecurityStamp] DEFAULT CONVERT(NVARCHAR(100), NEWID()),
    [ConcurrencyStamp] NVARCHAR(100) NOT NULL CONSTRAINT [DF_Users_ConcurrencyStamp] DEFAULT CONVERT(NVARCHAR(100), NEWID()),
    [CreatedAt] DATETIME2 NOT NULL CONSTRAINT [DF_Users_CreatedAt] DEFAULT GETUTCDATE(),
    [CreatedBy] UNIQUEIDENTIFIER NOT NULL,
    [ModifiedAt] DATETIME2 NULL,
    [ModifiedBy] UNIQUEIDENTIFIER NULL,
    [IsDeleted] BIT NOT NULL CONSTRAINT [DF_Users_IsDeleted] DEFAULT 0,
    [DeletedAt] DATETIME2 NULL,
    [DeletedBy] UNIQUEIDENTIFIER NULL,
    -- S20 (D-T20 A): the account's WebAuthn user handle, 64 random bytes set by its first
    -- passkey registration and never changed; never the account id (WebAuthn L3 §14.6.1).
    -- Appended last, so the publish is a plain ALTER TABLE ADD.
    [WebAuthnUserHandle] VARBINARY(64) NULL,
    -- Whose account it is: 1 the company's own team, 2 a person who uses the applications.
    -- It sorts the console's lists and grants nothing. The default is the wider group, so an
    -- account written by anything that does not say is never shown among the team.
    -- Appended last, so the publish is a plain ALTER TABLE ADD.
    [AccountType] TINYINT NOT NULL CONSTRAINT [DF_Users_AccountType] DEFAULT 2,

    CONSTRAINT [PK_Users] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_Users_Username] UNIQUE ([Username]),
    CONSTRAINT [UQ_Users_NormalizedEmail] UNIQUE ([NormalizedEmail]),
    CONSTRAINT [CK_Users_Status] CHECK ([Status] IN (1, 2, 3, 4)),
    CONSTRAINT [CK_Users_AccountType] CHECK ([AccountType] IN (1, 2))
);
GO

-- Status values: 1=Active, 2=Inactive, 3=Locked, 4=PendingVerification
-- AccountType values: 1=Team, 2=User
-- PreferredLanguage values: 'en', 'ar', 'tr', 'fr', 'zh', 'ur', 'fa'
-- Theme values: 'light', 'dark', 'system'
-- PhoneNumber holds v2-prefixed AES-256-GCM ciphertext under the per-user DEK
-- (UserEncryptionKeys); legacy plaintext values remain readable until the
-- one-time re-encryption migration completes. Not sortable/searchable.

-- Indexes
CREATE NONCLUSTERED INDEX [IX_Users_NormalizedEmail]
ON [dbo].[Users] ([NormalizedEmail])
WHERE [IsDeleted] = 0;
GO

CREATE NONCLUSTERED INDEX [IX_Users_Username]
ON [dbo].[Users] ([Username])
WHERE [IsDeleted] = 0;
GO

CREATE NONCLUSTERED INDEX [IX_Users_Status]
ON [dbo].[Users] ([Status])
WHERE [IsDeleted] = 0;
GO

CREATE NONCLUSTERED INDEX [IX_Users_CreatedAt]
ON [dbo].[Users] ([CreatedAt] DESC);
GO

-- The two tabs of the console's Users page: the team is a handful of rows among any number of
-- people, newest first.
CREATE NONCLUSTERED INDEX [IX_Users_AccountType]
ON [dbo].[Users] ([AccountType], [CreatedAt] DESC)
WHERE [IsDeleted] = 0;
GO

CREATE NONCLUSTERED INDEX [IX_Users_LastLoginUtc]
ON [dbo].[Users] ([LastLoginUtc] DESC)
WHERE [IsDeleted] = 0;
GO

-- S20 (D-T20 A): the user handle is unique among the accounts that have one.
CREATE UNIQUE NONCLUSTERED INDEX [UX_Users_WebAuthnUserHandle]
ON [dbo].[Users] ([WebAuthnUserHandle])
WHERE [WebAuthnUserHandle] IS NOT NULL;
GO
