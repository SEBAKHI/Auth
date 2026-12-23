CREATE PROCEDURE [dbo].[sp_RevokeAllUserTokens]
    @UserId UNIQUEIDENTIFIER,
    @RevokedBy UNIQUEIDENTIFIER = NULL,
    @ReasonRevoked NVARCHAR(200) = N'All tokens revoked'
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Now DATETIME2 = GETUTCDATE();

    -- All active sessions first, then the tokens: the order a refresh takes them
    -- in (OI-114). The caller holds the owner's lock and the transaction. The
    -- index is named, so one person's sessions are never found through everyone's,
    -- and so is the one of the tokens below: it is the one of their indexes that a
    -- revocation does not change, so their rows are taken first here as elsewhere.
    DECLARE @Ended TABLE (
        [SessionId] UNIQUEIDENTIFIER NOT NULL,
        [ApplicationId] UNIQUEIDENTIFIER NULL,
        [ExpiresAt] DATETIME2 NOT NULL);

    UPDATE s
    SET [EndedAt] = @Now,
        [EndReason] = @ReasonRevoked
    OUTPUT inserted.[Id], inserted.[ApplicationId], inserted.[ExpiresAt]
        INTO @Ended ([SessionId], [ApplicationId], [ExpiresAt])
    FROM [dbo].[UserSessions] s WITH (FORCESEEK ([IX_UserSessions_UserId] ([UserId])))
    WHERE s.[UserId] = @UserId
      AND s.[EndedAt] IS NULL;

    -- Captured so the returned count can mean "live sessions actually taken
    -- away", not merely "rows touched". Callers act on that count: the refresh
    -- reuse path emails the account owner only when it is non-zero, and
    -- abandoned lineages that had simply expired must not trigger a security
    -- notice. They are still swept up by the UPDATE below - only the count
    -- excludes them.
    DECLARE @Revoked TABLE (
        [SessionId] UNIQUEIDENTIFIER NULL,
        [ApplicationId] UNIQUEIDENTIFIER NULL,
        [ExpiresAt] DATETIME2 NOT NULL);

    UPDATE t
    SET [RevokedAt] = @Now,
        [RevokedBy] = @RevokedBy,
        [ReasonRevoked] = @ReasonRevoked
    OUTPUT inserted.[SessionId], inserted.[ApplicationId], inserted.[ExpiresAt]
        INTO @Revoked ([SessionId], [ApplicationId], [ExpiresAt])
    FROM [dbo].[RefreshTokens] t WITH (FORCESEEK ([IX_RefreshTokens_UserId] ([UserId])))
    WHERE t.[UserId] = @UserId
      AND t.[RevokedAt] IS NULL;

    SELECT COUNT(*) AS [RevokedTokenCount]
    FROM @Revoked
    WHERE [ExpiresAt] > @Now;

    -- The sessions this call took away, so that each application holding one
    -- can be told (back-channel logout, OI-155 PR B2): those of the live
    -- tokens it revoked, which name their session even when the row had
    -- already ended or was never written, and the unexpired rows it ended. A second result, so a caller that reads only
    -- the count reads it as before. Expired ones are left out, as from the
    -- count: nothing issued under them can still be accepted.
    SELECT [SessionId], [ApplicationId]
    FROM @Revoked
    WHERE [SessionId] IS NOT NULL
      AND [ExpiresAt] > @Now
    UNION
    SELECT [SessionId], [ApplicationId]
    FROM @Ended
    WHERE [ExpiresAt] > @Now;
END
GO
