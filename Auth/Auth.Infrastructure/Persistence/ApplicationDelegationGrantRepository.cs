using System.Data;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Access;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of <see cref="IApplicationDelegationGrantRepository"/> (OI-293).
/// </summary>
public class ApplicationDelegationGrantRepository : IApplicationDelegationGrantRepository
{
    /// <summary>
    /// What makes the application aliased <c>a</c> an actor application: active, not deleted, and
    /// holding an unrevoked delegation key. Stated once, for the list and the lookup alike; the
    /// statements that use it pass <c>@DelegationPurpose</c>.
    /// </summary>
    internal const string ActorPredicate = @"a.[IsActive] = 1 AND a.[IsDeleted] = 0
            AND EXISTS (
                SELECT 1 FROM [dbo].[ApplicationMachineKeys] k
                WHERE k.[ApplicationId] = a.[Id] AND k.[RevokedAt] IS NULL AND k.[Purpose] = @DelegationPurpose)";

    internal const string ListActors = $@"
        SELECT a.[Id] AS [ApplicationId], a.[Code], a.[Name],
               CAST(CASE WHEN g.[ActorApplicationId] IS NULL THEN 0 ELSE 1 END AS BIT) AS [IsOpen],
               CAST(CASE WHEN {ActorPredicate} THEN 1 ELSE 0 END AS BIT) AS [IsActor],
               g.[RequestsPerMinutePerPerson]
        FROM [dbo].[Applications] a
        LEFT JOIN [dbo].[ApplicationDelegationGrants] g
            ON g.[TargetApplicationId] = @TargetApplicationId AND g.[ActorApplicationId] = a.[Id]
        WHERE a.[Id] <> @TargetApplicationId
          AND (g.[ActorApplicationId] IS NOT NULL OR ({ActorPredicate}))
        ORDER BY a.[Name], a.[Id]";

    internal const string FindActorCode = $@"
        SELECT a.[Code]
        FROM [dbo].[Applications] a
        WHERE a.[Id] = @ActorApplicationId AND {ActorPredicate}";

    /// <summary>
    /// The targets the consent page lists (OI-293 P5): the pairs open to the actor whose target is
    /// demanding no recent sign-in and admits the person by the one access rule (active and not
    /// deleted included), composed from <see cref="ApplicationAccessRepository.EntitlementPredicateSql"/>,
    /// never a copy of it. The predicate reads the target as <c>a</c>.
    /// </summary>
    internal const string ListTargetsForUser = $@"
        SELECT a.[Id] AS [ApplicationId], a.[Code], a.[Name]
        FROM [dbo].[ApplicationDelegationGrants] g
        INNER JOIN [dbo].[Applications] a ON a.[Id] = g.[TargetApplicationId]
        WHERE g.[ActorApplicationId] = @ActorApplicationId
          AND a.[Id] <> @ActorApplicationId
          AND a.[ReauthenticationMaxAgeMinutes] IS NULL
          AND {ApplicationAccessRepository.EntitlementPredicateSql}
        ORDER BY a.[Name], a.[Id]";

    /// <summary>
    /// The insert, only while the pair is absent. The existence check holds an update range lock to
    /// the end of the statement, so two concurrent openings of one pair serialize and the second
    /// writes nothing, its rate limit included; the primary key is the backstop.
    /// </summary>
    internal const string InsertIfAbsent = @"
        INSERT INTO [dbo].[ApplicationDelegationGrants] ([TargetApplicationId], [ActorApplicationId], [CreatedAt], [CreatedBy], [RequestsPerMinutePerPerson])
        SELECT @TargetApplicationId, @ActorApplicationId, @CreatedAt, @CreatedBy, @RequestsPerMinutePerPerson
        WHERE NOT EXISTS (
            SELECT 1 FROM [dbo].[ApplicationDelegationGrants] WITH (UPDLOCK, HOLDLOCK)
            WHERE [TargetApplicationId] = @TargetApplicationId AND [ActorApplicationId] = @ActorApplicationId)";

    internal const string Delete = @"
        DELETE FROM [dbo].[ApplicationDelegationGrants]
        WHERE [TargetApplicationId] = @TargetApplicationId AND [ActorApplicationId] = @ActorApplicationId";

    /// <summary>
    /// The rate limit of an open pair (OI-309), in one statement: the row it updates is the row it
    /// reads back, so the before and after are exact under a race; no row means the pair is not
    /// open, and nothing is inserted. <c>OUTPUT</c> without <c>INTO</c> needs a table without an
    /// enabled trigger (SQL Server error 334 otherwise): a trigger added to the table must come
    /// with an <c>OUTPUT … INTO</c> here.
    /// </summary>
    internal const string SetRequestLimit = @"
        UPDATE [dbo].[ApplicationDelegationGrants]
        SET [RequestsPerMinutePerPerson] = @RequestsPerMinutePerPerson
        OUTPUT deleted.[RequestsPerMinutePerPerson] AS [Before], inserted.[RequestsPerMinutePerPerson] AS [After]
        WHERE [TargetApplicationId] = @TargetApplicationId AND [ActorApplicationId] = @ActorApplicationId";

    /// <summary>
    /// The token exchange's step 11 (OI-309): the open pair and its rate limit, in one read. No
    /// row means the pair is not open.
    /// </summary>
    internal const string FindOpenPair = @"
        SELECT [RequestsPerMinutePerPerson]
        FROM [dbo].[ApplicationDelegationGrants]
        WHERE [TargetApplicationId] = @TargetApplicationId AND [ActorApplicationId] = @ActorApplicationId";

    internal const string Exists = @"
        SELECT CASE WHEN EXISTS (
            SELECT 1 FROM [dbo].[ApplicationDelegationGrants]
            WHERE [TargetApplicationId] = @TargetApplicationId AND [ActorApplicationId] = @ActorApplicationId)
        THEN 1 ELSE 0 END";

    private readonly IDbConnectionFactory _connectionFactory;

    public ApplicationDelegationGrantRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DelegationActorRow>> ListActorsAsync(
        Guid targetApplicationId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var rows = await connection.QueryAsync<DelegationActorRow>(new CommandDefinition(
            ListActors,
            new { TargetApplicationId = targetApplicationId, DelegationPurpose = (byte)MachineKeyPurpose.Delegation },
            cancellationToken: cancellationToken));

        return rows.ToList();
    }

    /// <inheritdoc />
    public async Task<string?> FindActorCodeAsync(Guid actorApplicationId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.QuerySingleOrDefaultAsync<string?>(new CommandDefinition(
            FindActorCode,
            new { ActorApplicationId = actorApplicationId, DelegationPurpose = (byte)MachineKeyPurpose.Delegation },
            cancellationToken: cancellationToken));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DelegationTargetRow>> ListTargetsForUserAsync(
        Guid actorApplicationId, Guid userId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var rows = await connection.QueryAsync<DelegationTargetRow>(new CommandDefinition(
            ListTargetsForUser,
            new { ActorApplicationId = actorApplicationId, UserId = userId, Everyone = (byte)ApplicationAccessMode.Everyone },
            cancellationToken: cancellationToken));

        return rows.ToList();
    }

    /// <inheritdoc />
    public async Task<bool> TryAddAsync(ApplicationDelegationGrant grant, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var parameters = new DynamicParameters();
        parameters.Add("TargetApplicationId", grant.TargetApplicationId);
        parameters.Add("ActorApplicationId", grant.ActorApplicationId);
        // DATETIME2, not Dapper's default DATETIME, which rounds to about 3 ms.
        parameters.Add("CreatedAt", grant.CreatedAt, DbType.DateTime2);
        parameters.Add("CreatedBy", grant.CreatedBy);
        parameters.Add("RequestsPerMinutePerPerson", grant.RequestsPerMinutePerPerson, DbType.Int32);

        try
        {
            var inserted = await connection.ExecuteAsync(new CommandDefinition(
                InsertIfAbsent, parameters, cancellationToken: cancellationToken));

            return inserted == 1;
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            // PK_ApplicationDelegationGrants: a concurrent opening of the same pair stored it first.
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryRemoveAsync(
        Guid targetApplicationId, Guid actorApplicationId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var removed = await connection.ExecuteAsync(new CommandDefinition(
            Delete,
            new { TargetApplicationId = targetApplicationId, ActorApplicationId = actorApplicationId },
            cancellationToken: cancellationToken));

        return removed > 0;
    }

    /// <inheritdoc />
    public async Task<DelegationRequestLimitChange?> TrySetRequestLimitAsync(
        Guid targetApplicationId, Guid actorApplicationId, int? requestsPerMinutePerPerson, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var parameters = new DynamicParameters();
        parameters.Add("TargetApplicationId", targetApplicationId);
        parameters.Add("ActorApplicationId", actorApplicationId);
        // Typed, so a null is sent as an INT NULL rather than an untyped one.
        parameters.Add("RequestsPerMinutePerPerson", requestsPerMinutePerPerson, DbType.Int32);

        return await connection.QuerySingleOrDefaultAsync<DelegationRequestLimitChange>(new CommandDefinition(
            SetRequestLimit, parameters, cancellationToken: cancellationToken));
    }

    /// <inheritdoc />
    public async Task<DelegationPairRow?> FindOpenPairAsync(
        Guid targetApplicationId, Guid actorApplicationId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.QuerySingleOrDefaultAsync<DelegationPairRow>(new CommandDefinition(
            FindOpenPair,
            new { TargetApplicationId = targetApplicationId, ActorApplicationId = actorApplicationId },
            cancellationToken: cancellationToken));
    }

    /// <inheritdoc />
    public async Task<bool> ExistsAsync(
        Guid targetApplicationId, Guid actorApplicationId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var exists = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            Exists,
            new { TargetApplicationId = targetApplicationId, ActorApplicationId = actorApplicationId },
            cancellationToken: cancellationToken));

        return exists == 1;
    }
}
