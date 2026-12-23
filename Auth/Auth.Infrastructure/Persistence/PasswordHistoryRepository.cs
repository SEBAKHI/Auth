using System.Data;
using Auth.Domain.Interfaces.Repositories;
using Dapper;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the password history repository.
/// </summary>
public class PasswordHistoryRepository : IPasswordHistoryRepository
{
    private readonly IDbConnectionFactory _connectionFactory;

    public PasswordHistoryRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    // From the account's own row, so the password that joins the history is the one being replaced, also
    // when a reset follows a change it did not see. An account with no password adds nothing.
    internal const string AddOutgoingSql = @"
            INSERT INTO [dbo].[PasswordHistory] ([Id], [UserId], [PasswordHash], [CreatedAt])
            SELECT NEWID(), [Id], [PasswordHash], GETUTCDATE()
            FROM [dbo].[Users]
            WHERE [Id] = @UserId
              AND [PasswordHash] IS NOT NULL";

    /// <summary>
    /// The account's password joins its history, inside the transaction that replaces it and before the
    /// statement that does.
    /// </summary>
    internal static Task AddOutgoingAsync(
        IDbConnection connection, IDbTransaction transaction, Guid userId, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition(
            AddOutgoingSql, new { UserId = userId }, transaction, cancellationToken: cancellationToken));

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetRecentHashesAsync(
        Guid userId,
        int count,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var hashes = await connection.QueryAsync<string>(@"
            SELECT TOP (@Count) [PasswordHash]
            FROM [dbo].[PasswordHistory]
            WHERE [UserId] = @UserId
            ORDER BY [CreatedAt] DESC",
            new { UserId = userId, Count = count });

        return hashes.ToList().AsReadOnly();
    }

    /// <inheritdoc />
    public async Task CleanupOldHistoryAsync(
        Guid userId,
        int keepCount,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Delete password history entries beyond the keepCount, keeping the most recent ones
        await connection.ExecuteAsync(@"
            WITH RankedHistory AS (
                SELECT [Id],
                       ROW_NUMBER() OVER (ORDER BY [CreatedAt] DESC) AS RowNum
                FROM [dbo].[PasswordHistory]
                WHERE [UserId] = @UserId
            )
            DELETE FROM [dbo].[PasswordHistory]
            WHERE [Id] IN (
                SELECT [Id] FROM RankedHistory WHERE RowNum > @KeepCount
            )",
            new { UserId = userId, KeepCount = keepCount });
    }
}
