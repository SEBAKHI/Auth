CREATE TABLE [dbo].[LoginAttempts]
(
    [Id] UNIQUEIDENTIFIER NOT NULL CONSTRAINT [DF_LoginAttempts_Id] DEFAULT NEWID(),
    [UserId] UNIQUEIDENTIFIER NULL,
    [Username] NVARCHAR(255) NOT NULL,
    [ApplicationId] UNIQUEIDENTIFIER NULL,
    [IpAddress] NVARCHAR(45) NOT NULL,
    [UserAgent] NVARCHAR(500) NULL,
    [AttemptedAt] DATETIME2 NOT NULL CONSTRAINT [DF_LoginAttempts_AttemptedAt] DEFAULT GETUTCDATE(),
    [IsSuccessful] BIT NOT NULL CONSTRAINT [DF_LoginAttempts_IsSuccessful] DEFAULT 0,
    [FailureReason] NVARCHAR(100) NULL,
    [TwoFactorChallengeId] UNIQUEIDENTIFIER NULL,
    -- The source of the attempt as the rate limits count it (OI-326 PR E): the network, an IPv4
    -- address or an IPv6 /64 (RateLimitAddress.Network), and the IPv6 /48 (NULL for IPv4). Written
    -- with IpAddress, from the same trusted client address. The per-source ceiling and the familiar
    -- source read them; a row written before them (NULL) is read by its IpAddress until that
    -- transitional read is removed (SUNSET(OI-326), 30 days after the deploy). Last, and nullable without a default,
    -- so the API before them keeps writing rows while the schema is ahead of it.
    [SourceKey] NVARCHAR(64) NULL,
    [SourceWideKey] NVARCHAR(64) NULL,

    CONSTRAINT [PK_LoginAttempts] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [FK_LoginAttempts_Users] FOREIGN KEY ([UserId]) REFERENCES [dbo].[Users]([Id]),
    CONSTRAINT [FK_LoginAttempts_Applications] FOREIGN KEY ([ApplicationId]) REFERENCES [dbo].[Applications]([Id])
);
GO

-- UserId is NULL when user not found.
-- Username stores the attempted username/email.
--
-- ONE ROW PER SIGN-IN CEREMONY, not per HTTP request. A two-factor sign-in spans
-- two requests: the row is opened when the challenge is issued and closed when the
-- second factor settles it. A successful settlement also writes the IpAddress, its
-- two source keys and the UserAgent of the request that completed it, in place of the opening request's, so
-- the row names where the sign-in was completed; a value that request lacks keeps the
-- opening one. A refused ceremony keeps the opening request's: where the password was
-- proven. The opening address also stays on the TwoFactorChallenges row. A sign-in held
-- for a new password (OI-318) is one row too: written, or its open ceremony settled, with
-- 'Password change required', and settled again by its Id, by the same rules, when the
-- person has chosen one. The states are encoded in columns that already existed, which is
-- why there is no separate status column:
--
--   IsSuccessful | FailureReason | TwoFactorChallengeId | meaning
--   -------------+---------------+----------------------+------------------------------
--        0       |     NULL      |        <id>          | ceremony open. Read as "not
--                |               |                      | completed" once older than
--                |               |                      | the challenge lifetime.
--        1       |     NULL      |        <id>          | second factor accepted
--        0       |    '...'      |        <id>          | ceremony settled as a failure
--        1       |     NULL      |        NULL          | sign-in with no second factor
--        0       |    '...'      |        NULL          | rejected before any challenge
--        0       | 'Password     |     <id> or NULL     | held for a new password: a
--                |  change       |                      | failure that counts while it
--                |  required'    |                      | stands, a success once the
--                |               |                      | sign-in is completed
--
-- IsSuccessful = 0 AND FailureReason IS NULL is otherwise unreachable (the failure
-- factory demands a reason), which is what makes it a safe marker for "open". The
-- natural predicate for a real failure is therefore "failed AND has a reason".
--
-- TwoFactorChallengeId is a soft reference to TwoFactorChallenges with NO foreign
-- key on purpose: challenges are purged on a 7-day policy and attempts on a 365-day
-- one, and an account purge deletes the challenges while only anonymising the
-- attempts -- a constraint in either direction would eventually block a delete.
-- The read path LEFT JOINs it for the failed-code count and tolerates a missing row.
--
-- FailureReason holds prose a person reads, not a code. The values the application
-- actually writes are: 'User not found', 'Account locked', 'Source locked' (this
-- client address had spent its own allowance of wrong passwords against the
-- account), 'No password set', 'Invalid password', 'Email not confirmed',
-- 'Too many incorrect verification codes', 'Maximum concurrent sessions reached',
-- 'Password change required' (the account owes a new password),
-- and the localized description of a failed account-status check.
-- WARNING: DashboardStatsRepository hardcodes N'Account locked', and the per-source
-- lockout ceiling (LoginAttemptRepository.HasReachedSourceFailureCeilingAsync)
-- counts only N'Invalid password' rows. LoginAttemptRepository.SettleHeldSignInAsync
-- settles only a 'Password change required' row. The sign-in handlers write the three from
-- Auth.Domain.Constants.LoginFailureReasons; changing a literal in one place
-- silently zeroes a control rather than failing.

-- Indexes
CREATE NONCLUSTERED INDEX [IX_LoginAttempts_UserId]
ON [dbo].[LoginAttempts] ([UserId], [AttemptedAt] DESC);
GO

CREATE NONCLUSTERED INDEX [IX_LoginAttempts_IpAddress]
ON [dbo].[LoginAttempts] ([IpAddress], [AttemptedAt] DESC);
GO

CREATE NONCLUSTERED INDEX [IX_LoginAttempts_AttemptedAt]
ON [dbo].[LoginAttempts] ([AttemptedAt] DESC);
GO

CREATE NONCLUSTERED INDEX [IX_LoginAttempts_Username]
ON [dbo].[LoginAttempts] ([Username], [AttemptedAt] DESC);
GO

CREATE NONCLUSTERED INDEX [IX_LoginAttempts_ApplicationId]
ON [dbo].[LoginAttempts] ([ApplicationId], [AttemptedAt] DESC);
GO
