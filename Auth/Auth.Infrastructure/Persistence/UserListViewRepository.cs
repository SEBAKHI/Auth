using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the saved views of the Users page.
/// </summary>
public sealed class UserListViewRepository : IUserListViewRepository
{
    private const string SelectColumns =
        "[Id], [OwnerId], [Name], [Query], [Layout], [IsShared], [CreatedAt], [ModifiedAt]";

    private readonly IDbConnectionFactory _connectionFactory;

    public UserListViewRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UserListView>> GetVisibleToAsync(Guid userId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var rows = await connection.QueryAsync<Row>(new CommandDefinition($@"
            SELECT {SelectColumns}
            FROM [dbo].[UserListViews]
            WHERE [OwnerId] = @UserId OR [IsShared] = 1
            ORDER BY [Name], [Id]",
            new { UserId = userId },
            cancellationToken: cancellationToken));

        return rows.Select(row => row.ToEntity()).ToList();
    }

    /// <inheritdoc />
    public async Task<UserListView?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition($@"
            SELECT {SelectColumns} FROM [dbo].[UserListViews] WHERE [Id] = @Id",
            new { Id = id },
            cancellationToken: cancellationToken));

        return row?.ToEntity();
    }

    /// <inheritdoc />
    public async Task<int> CountOwnedByAsync(Guid ownerId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM [dbo].[UserListViews] WHERE [OwnerId] = @OwnerId",
            new { OwnerId = ownerId },
            cancellationToken: cancellationToken));
    }

    /// <inheritdoc />
    public Task<bool> TryCreateAsync(UserListView view, CancellationToken cancellationToken) =>
        TryWriteAsync(@"
            INSERT INTO [dbo].[UserListViews]
                ([Id], [OwnerId], [Name], [Query], [Layout], [IsShared], [CreatedAt], [ModifiedAt])
            VALUES
                (@Id, @OwnerId, @Name, @Query, @Layout, @IsShared, @CreatedAt, @ModifiedAt)",
            view, cancellationToken);

    /// <inheritdoc />
    public Task<bool> TryUpdateAsync(UserListView view, CancellationToken cancellationToken) =>
        TryWriteAsync(@"
            UPDATE [dbo].[UserListViews]
            SET [Name] = @Name, [Query] = @Query, [Layout] = @Layout, [IsShared] = @IsShared,
                [ModifiedAt] = @ModifiedAt
            WHERE [Id] = @Id AND [OwnerId] = @OwnerId",
            view, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(
        Guid id, Guid userId, bool mayDeleteShared, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var affected = await connection.ExecuteAsync(new CommandDefinition(@"
            DELETE FROM [dbo].[UserListViews]
            WHERE [Id] = @Id AND ([OwnerId] = @UserId OR (@MayDeleteShared = 1 AND [IsShared] = 1))",
            new { Id = id, UserId = userId, MayDeleteShared = mayDeleteShared },
            cancellationToken: cancellationToken));

        return affected == 1;
    }

    private async Task<bool> TryWriteAsync(string statement, UserListView view, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                statement,
                new
                {
                    view.Id,
                    view.OwnerId,
                    view.Name,
                    view.Query,
                    view.Layout,
                    view.IsShared,
                    view.CreatedAt,
                    view.ModifiedAt
                },
                cancellationToken: cancellationToken));
            return true;
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            // UX_UserListViews_OwnerName. The index decides, not a read before the write: two
            // saves of one name can race.
            return false;
        }
    }

    private sealed record Row
    {
        public Guid Id { get; init; }
        public Guid? OwnerId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Query { get; init; } = string.Empty;
        public string Layout { get; init; } = string.Empty;
        public bool IsShared { get; init; }
        public DateTime CreatedAt { get; init; }
        public DateTime? ModifiedAt { get; init; }

        public UserListView ToEntity() =>
            new(Id, OwnerId, Name, Query, Layout, IsShared, CreatedAt, ModifiedAt);
    }
}
