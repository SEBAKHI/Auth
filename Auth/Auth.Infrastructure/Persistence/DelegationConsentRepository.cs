using System.Data;
using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of <see cref="IDelegationConsentRepository"/> (OI-293 P5).
/// </summary>
public class DelegationConsentRepository : IDelegationConsentRepository
{
    /// <summary>
    /// The insert, only while the agreement is absent. The existence check holds an update range
    /// lock to the end of the statement, so two agreements sent at the same moment serialize and
    /// the second writes nothing; the primary key is the backstop.
    /// </summary>
    internal const string InsertIfAbsent = @"
        INSERT INTO [dbo].[DelegationConsents] ([UserId], [ApplicationId], [RedirectOrigin], [GrantedAt])
        SELECT @UserId, @ApplicationId, @RedirectOrigin, @GrantedAt
        WHERE NOT EXISTS (
            SELECT 1 FROM [dbo].[DelegationConsents] WITH (UPDLOCK, HOLDLOCK)
            WHERE [UserId] = @UserId AND [ApplicationId] = @ApplicationId AND [RedirectOrigin] = @RedirectOrigin)";

    /// <summary>The agreement for one program address: a seek on the whole primary key.</summary>
    internal const string Exists = @"
        SELECT CASE WHEN EXISTS (
            SELECT 1 FROM [dbo].[DelegationConsents]
            WHERE [UserId] = @UserId AND [ApplicationId] = @ApplicationId AND [RedirectOrigin] = @RedirectOrigin)
        THEN 1 ELSE 0 END";

    /// <summary>An agreement for any program address: a seek on the primary key's first two columns.</summary>
    internal const string ExistsForAnyOrigin = @"
        SELECT CASE WHEN EXISTS (
            SELECT 1 FROM [dbo].[DelegationConsents]
            WHERE [UserId] = @UserId AND [ApplicationId] = @ApplicationId)
        THEN 1 ELSE 0 END";

    private readonly IDbConnectionFactory _connectionFactory;

    public DelegationConsentRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<bool> TryAddAsync(DelegationConsent consent, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var parameters = new DynamicParameters();
        parameters.Add("UserId", consent.UserId);
        parameters.Add("ApplicationId", consent.ApplicationId);
        parameters.Add("RedirectOrigin", consent.RedirectOrigin, DbType.String, size: RedirectOrigin.MaxLength);
        // DATETIME2, not Dapper's default DATETIME, which rounds to about 3 ms.
        parameters.Add("GrantedAt", consent.GrantedAt, DbType.DateTime2);

        try
        {
            var inserted = await connection.ExecuteAsync(new CommandDefinition(
                InsertIfAbsent, parameters, cancellationToken: cancellationToken));

            return inserted == 1;
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            // PK_DelegationConsents: a concurrent agreement of the same three stored it first.
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<bool> ExistsAsync(
        Guid userId, Guid applicationId, RedirectOrigin origin, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(origin);

        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var parameters = new DynamicParameters();
        parameters.Add("UserId", userId);
        parameters.Add("ApplicationId", applicationId);
        parameters.Add("RedirectOrigin", origin.Value, DbType.String, size: RedirectOrigin.MaxLength);

        var exists = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            Exists, parameters, cancellationToken: cancellationToken));

        return exists == 1;
    }

    /// <inheritdoc />
    public async Task<bool> ExistsForAnyOriginAsync(
        Guid userId, Guid applicationId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var exists = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            ExistsForAnyOrigin,
            new { UserId = userId, ApplicationId = applicationId },
            cancellationToken: cancellationToken));

        return exists == 1;
    }
}
