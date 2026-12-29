CREATE TABLE [dbo].[AccountDeletionVerifications]
(
    [Id] UNIQUEIDENTIFIER NOT NULL CONSTRAINT [DF_AccountDeletionVerifications_Id] DEFAULT NEWID(),
    [UserId] UNIQUEIDENTIFIER NULL,
    [Email] NVARCHAR(255) NOT NULL,            -- Email the OTP was sent to
    [OtpHash] NVARCHAR(500) NOT NULL,          -- Keyed hash of 6-digit OTP
    [ExpiresAt] DATETIME2 NOT NULL,
    [UsedAt] DATETIME2 NULL,
    [AttemptCount] INT NOT NULL CONSTRAINT [DF_AccountDeletionVerifications_AttemptCount] DEFAULT 0,
    [CreatedAt] DATETIME2 NOT NULL CONSTRAINT [DF_AccountDeletionVerifications_CreatedAt] DEFAULT GETUTCDATE(),

    CONSTRAINT [PK_AccountDeletionVerifications] PRIMARY KEY CLUSTERED ([Id])
);
GO

-- Deletion re-authentication OTPs: passwordless in-app requests and the public
-- no-login deletion flow. Mirrors EmailVerificationTokens semantics (keyed
-- hash, 15-minute expiry, max 5 attempts). UserId is a loose reference (no FK):
-- these rows belong to accounts that are about to be deleted, so nothing may
-- block or outlive the purge. The retention sweep deletes a row, used or not, a
-- day after it expired: until then it counts in the wrong codes of the account's day.

-- No query reads by [Email]: the codes are looked up and counted by [UserId].
CREATE NONCLUSTERED INDEX [IX_AccountDeletionVerifications_Email_CreatedAt]
ON [dbo].[AccountDeletionVerifications] ([Email], [CreatedAt] DESC)
WHERE [UsedAt] IS NULL;
GO

-- The unused codes by their expiry. The retention sweep takes the used ones as
-- well, a day after they expired, so this index covers only a part of its set.
CREATE NONCLUSTERED INDEX [IX_AccountDeletionVerifications_ExpiresAt]
ON [dbo].[AccountDeletionVerifications] ([ExpiresAt])
WHERE [UsedAt] IS NULL;
GO

CREATE NONCLUSTERED INDEX [IX_AccountDeletionVerifications_UserId]
ON [dbo].[AccountDeletionVerifications] ([UserId], [CreatedAt] DESC);
GO
