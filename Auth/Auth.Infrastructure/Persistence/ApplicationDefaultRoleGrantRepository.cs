using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Dapper;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of <see cref="IApplicationDefaultRoleGrantRepository"/> (OI-293 P3).
/// </summary>
public class ApplicationDefaultRoleGrantRepository : IApplicationDefaultRoleGrantRepository
{
    internal const string Exists = @"
        SELECT CASE WHEN EXISTS (
            SELECT 1 FROM [dbo].[ApplicationDefaultRoleGrants]
            WHERE [ApplicationId] = @ApplicationId AND [UserId] = @UserId)
        THEN 1 ELSE 0 END";

    /// <summary>
    /// The grant row and the role, in one serializable transaction of one batch. The existence
    /// check holds an update range lock on the person's row to the end of the transaction, so two
    /// entries at the same moment serialize: the second finds the row and writes nothing. The role
    /// is written only when the row was written now, and only when the person holds no active,
    /// unexpired assignment of it (scoped to the application, or unscoped, as the token claims read
    /// it), so an assignment someone else made is never rewritten. An inactive or expired one of the
    /// same scope is made active again, without expiry, by the system account; otherwise a new one
    /// is inserted. The grant row is always taken before the role rows: the person's purge deletes
    /// it before theirs, in the same order. Times are the server's, as DATETIME2.
    /// </summary>
    internal const string GrantOnce = @"
        SET XACT_ABORT ON;
        SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
        BEGIN TRANSACTION;

        BEGIN TRY
            DECLARE @Outcome INT = @AlreadyGranted;
            DECLARE @Now DATETIME2 = SYSUTCDATETIME();

            IF NOT EXISTS (
                SELECT 1 FROM [dbo].[ApplicationDefaultRoleGrants] WITH (UPDLOCK, HOLDLOCK)
                WHERE [ApplicationId] = @ApplicationId AND [UserId] = @UserId)
            BEGIN
                INSERT INTO [dbo].[ApplicationDefaultRoleGrants] ([ApplicationId], [UserId], [RoleId], [GrantedAt])
                VALUES (@ApplicationId, @UserId, @RoleId, @Now);
            END
            ELSE
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM [dbo].[UserRoles] WITH (UPDLOCK, HOLDLOCK)
                    WHERE [UserId] = @UserId
                      AND [RoleId] = @RoleId
                      AND ([ApplicationId] = @ApplicationId OR [ApplicationId] IS NULL)
                      AND [IsActive] = 1
                      AND ([ExpiresAt] IS NULL OR [ExpiresAt] > GETUTCDATE()))
                BEGIN
                    SET @Outcome = @AlreadyHeld;
                END
                ELSE
                BEGIN
                    UPDATE [dbo].[UserRoles] WITH (UPDLOCK, HOLDLOCK)
                    SET [AssignedAt] = @Now,
                        [AssignedBy] = @AssignedBy,
                        [ExpiresAt] = NULL,
                        [IsActive] = 1
                    WHERE [UserId] = @UserId
                      AND [RoleId] = @RoleId
                      AND [ApplicationId] = @ApplicationId;

                    IF @@ROWCOUNT = 0
                    BEGIN
                        INSERT INTO [dbo].[UserRoles] (
                            [UserId], [RoleId], [ApplicationId], [AssignedAt], [AssignedBy], [ExpiresAt], [IsActive]
                        ) VALUES (
                            @UserId, @RoleId, @ApplicationId, @Now, @AssignedBy, NULL, 1
                        );
                    END;

                    SET @Outcome = @Given;
                END;
            END;

            COMMIT TRANSACTION;
            SELECT @Outcome;
        END TRY
        BEGIN CATCH
            IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
            THROW;
        END CATCH;";

    private readonly IDbConnectionFactory _connectionFactory;

    public ApplicationDefaultRoleGrantRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<bool> ExistsAsync(Guid applicationId, Guid userId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            Exists,
            new { ApplicationId = applicationId, UserId = userId },
            cancellationToken: cancellationToken));
    }

    /// <inheritdoc />
    public async Task<DefaultMemberRoleGrantOutcome> GrantOnceAsync(
        Guid applicationId,
        Guid userId,
        Guid roleId,
        Guid assignedBy,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var outcome = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            GrantOnce,
            new
            {
                ApplicationId = applicationId,
                UserId = userId,
                RoleId = roleId,
                AssignedBy = assignedBy,
                AlreadyGranted = (int)DefaultMemberRoleGrantOutcome.AlreadyGranted,
                Given = (int)DefaultMemberRoleGrantOutcome.Given,
                AlreadyHeld = (int)DefaultMemberRoleGrantOutcome.AlreadyHeld,
            },
            cancellationToken: cancellationToken));

        return (DefaultMemberRoleGrantOutcome)outcome;
    }
}
