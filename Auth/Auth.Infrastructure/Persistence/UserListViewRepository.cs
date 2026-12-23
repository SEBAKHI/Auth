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
    /// The limit and the insert in one statement. The count reads the owner's views under an update lock
    /// held to the end of the statement (HOLDLOCK makes it a range lock), so a second save of the same
    /// owner waits, then counts the first one's row. FORCESEEK reads them by the owner's index: a small table is
    /// otherwise read whole, and owners who save at the same moment wait for each other's rows. PAGLOCK takes
    /// one lock where the owner's rows are, and not one for each row: a save whose name sorts before the others
    /// would otherwise wait for a second one that waits for it. It fits here because the index alone answers
    /// this count; where the table's own rows are read too, it makes different owners wait for each other.
    /// </summary>
    internal const string InsertUnderLimit = @"
            INSERT INTO [dbo].[UserListViews]
                ([Id], [OwnerId], [Name], [Query], [Layout], [IsShared], [CreatedAt], [ModifiedAt])
            SELECT @Id, @OwnerId, @Name, @Query, @Layout, @IsShared, @CreatedAt, @ModifiedAt
            WHERE (
                SELECT COUNT(*) FROM [dbo].[UserListViews] WITH (UPDLOCK, HOLDLOCK, FORCESEEK, PAGLOCK)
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
        await WriteAsync(InsertUnderLimit, view, cancellationToken, maxPerOwner) switch
        {
            null => UserListViewCreateOutcome.NameTaken,
            0 => UserListViewCreateOutcome.LimitReached,
            _ => UserListViewCreateOutcome.Created
        };

    /// <inheritdoc />
    public async Task<bool> TryUpdateAsync(UserListView view, CancellationToken cancellationToken) =>
        await WriteAsync(@"
            UPDATE [dbo].[UserListViews]
            SET [Name] = @Name, [Query] = @Query, [Layout] = @Layout, [IsShared] = @IsShared,
                [ModifiedAt] = @ModifiedAt
            WHERE [Id] = @Id AND [OwnerId] = @OwnerId",
            view, cancellationToken) is not null;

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
    private async Task<int?> WriteAsync(
        string statement, UserListView view, CancellationToken cancellationToken, int? maxPerOwner = null)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        try
        {
            return await connection.ExecuteAsync(new CommandDefinition(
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
                    view.ModifiedAt,
                    MaxPerOwner = maxPerOwner
                },
                cancellationToken: cancellationToken));
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            // UX_UserListViews_OwnerName. The index decides, not a read before the write: two
            // saves of one name can race.
            return null;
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
