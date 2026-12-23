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

    /// <summary>
    /// The limit and the insert in one statement, run under the owner's lock (<see cref="NamedLock"/>): a second
    /// save of the same owner waits, then counts the first one's row. FORCESEEK reads the owner's views by the
    /// owner's index: a small table is otherwise read whole, and a save waits for the rows of other owners.
    /// </summary>
    internal const string InsertUnderLimit = @"
            INSERT INTO [dbo].[UserListViews]
                ([Id], [OwnerId], [Name], [Query], [Layout], [IsShared], [CreatedAt], [ModifiedAt])
            SELECT @Id, @OwnerId, @Name, @Query, @Layout, @IsShared, @CreatedAt, @ModifiedAt
            WHERE (
                SELECT COUNT(*) FROM [dbo].[UserListViews] WITH (FORCESEEK)
                WHERE [OwnerId] = @OwnerId
            ) < @MaxPerOwner";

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
    public async Task<UserListViewCreateOutcome> TryCreateAsync(
        UserListView view, int maxPerOwner, CancellationToken cancellationToken) =>
        await UnlessNameTakenAsync(() => NamedLock.RunForOwnerAsync(
            _connectionFactory,
            view.OwnerId!.Value,
            (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                InsertUnderLimit,
                Values(view, maxPerOwner),
                transaction,
                cancellationToken: cancellationToken)),
            cancellationToken)) switch
        {
            null => UserListViewCreateOutcome.NameTaken,
            0 => UserListViewCreateOutcome.LimitReached,
            _ => UserListViewCreateOutcome.Created
        };

    /// <inheritdoc />
    public async Task<bool> TryUpdateAsync(UserListView view, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await UnlessNameTakenAsync(() => connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE [dbo].[UserListViews]
            SET [Name] = @Name, [Query] = @Query, [Layout] = @Layout, [IsShared] = @IsShared,
                [ModifiedAt] = @ModifiedAt
            WHERE [Id] = @Id AND [OwnerId] = @OwnerId",
            Values(view),
            cancellationToken: cancellationToken))) is not null;
    }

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

    /// <summary>The rows written; null when the owner already has a view with this name.</summary>
    private static async Task<int?> UnlessNameTakenAsync(Func<Task<int>> write)
    {
        try
        {
            return await write();
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            // UX_UserListViews_OwnerName. The index decides, not a read before the write: two
            // saves of one name can race.
            return null;
        }
    }

    private static object Values(UserListView view, int? maxPerOwner = null) => new
    {
        view.Id,
        view.OwnerId,
        view.Name,
        view.Query,
        view.Layout,
        view.IsShared,
        view.CreatedAt,
        view.ModifiedAt,
        MaxPerOwner = maxPerOwner
    };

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
