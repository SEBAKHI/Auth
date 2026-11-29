CREATE PROCEDURE [dbo].[sp_RevokeAllUserTokens]
    @UserId UNIQUEIDENTIFIER,
    @RevokedBy UNIQUEIDENTIFIER = NULL,
    @ReasonRevoked NVARCHAR(200) = N'All tokens revoked'
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Now DATETIME2 = GETUTCDATE();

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

    UPDATE [dbo].[RefreshTokens]
    SET [RevokedAt] = @Now,
        [RevokedBy] = @RevokedBy,
        [ReasonRevoked] = @ReasonRevoked
    OUTPUT inserted.[SessionId], inserted.[ApplicationId], inserted.[ExpiresAt]
        INTO @Revoked ([SessionId], [ApplicationId], [ExpiresAt])
    WHERE [UserId] = @UserId
      AND [RevokedAt] IS NULL;

    -- Also end all active sessions
    DECLARE @Ended TABLE (
        [SessionId] UNIQUEIDENTIFIER NOT NULL,
        [ApplicationId] UNIQUEIDENTIFIER NULL,
        [ExpiresAt] DATETIME2 NOT NULL);

    UPDATE [dbo].[UserSessions]
    SET [EndedAt] = @Now,
        [EndReason] = @ReasonRevoked
    OUTPUT inserted.[Id], inserted.[ApplicationId], inserted.[ExpiresAt]
        INTO @Ended ([SessionId], [ApplicationId], [ExpiresAt])
    WHERE [UserId] = @UserId
      AND [EndedAt] IS NULL;

    SELECT COUNT(*) AS [RevokedTokenCount]
    FROM @Revoked
    WHERE [ExpiresAt] > @Now;

    -- The sessions this call took away, so that each application holding one
    -- can be told (back-channel logout, OI-155 PR B2): those of the live
    -- tokens it revoked, which name their session even when the row was
    -- already ended by the expiry sweep or was never written, and the
    -- unexpired rows it ended. A second result, so a caller that reads only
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
