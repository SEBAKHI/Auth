using System.Data;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Authentication;
using Dapper;
using Auth.Domain.ValueObjects;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the refresh token repository.
/// </summary>
public class RefreshTokenRepository : IRefreshTokenRepository
{
    // The widths of RefreshTokens.ReasonRevoked and UserSessions.EndReason.
    private const int ReasonRevokedMaxLength = 200;
    private const int EndReasonMaxLength = 100;

    private readonly IDbConnectionFactory _connectionFactory;

    public RefreshTokenRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<RefreshToken?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<RefreshTokenDto>(
            "SELECT * FROM [dbo].[RefreshTokens] WHERE [Id] = @Id",
            new { Id = id });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public async Task<RefreshToken?> GetByTokenHashAsync(CredentialHashCandidates candidates, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Use inline query instead of stored procedure to avoid column mapping issues.
        // Every fingerprint the token may be stored under (S11): one random token
        // matches one row at most, whichever key stored it.
        var dto = await connection.QueryFirstOrDefaultAsync<RefreshTokenDto>(@"
            SELECT * FROM [dbo].[RefreshTokens]
            WHERE [TokenHash] IN @Hashes",
            new { Hashes = candidates.ValuesFor(CredentialPurpose.RefreshToken) });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public async Task<RefreshToken?> GetByStoredTokenHashAsync(StoredCredentialHash storedHash, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // The value exactly as another row stored it: never re-derived, so it finds the
        // row under whatever key wrote it.
        var dto = await connection.QueryFirstOrDefaultAsync<RefreshTokenDto>(@"
            SELECT * FROM [dbo].[RefreshTokens]
            WHERE [TokenHash] = @StoredHash",
            new { StoredHash = storedHash.Value });

        return dto?.ToEntity();
    }

    /// <summary>
    /// The one insert of a refresh token, inside the caller's transaction: every token is written with
    /// its session's row (OI-114).
    /// </summary>
    internal static Task InsertAsync(
        IDbConnection connection, IDbTransaction transaction, RefreshToken token, CancellationToken cancellationToken) =>
        // Positional: @IdpSessionId then @RequiresClientAuthentication are the procedure's
        // last parameters, so they go last, in that order.
        connection.ExecuteAsync(new CommandDefinition(
            "EXEC [dbo].[sp_CreateRefreshToken] @UserId, @TokenHash, @JwtId, @ApplicationId, @DeviceInfo, @IpAddress, @ExpiresAt, @SessionId, @Scope, @IdpSessionId, @RequiresClientAuthentication",
            new
            {
                token.UserId,
                token.TokenHash,
                token.JwtId,
                token.ApplicationId,
                token.DeviceInfo,
                token.IpAddress,
                token.ExpiresAt,
                token.SessionId,
                token.Scope,
                token.IdpSessionId,
                RequiresClientAuthentication = BoundFlag(token)
            },
            transaction,
            cancellationToken: cancellationToken));

    /// <inheritdoc />
    public async Task UpdateAsync(RefreshToken token, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(@"
            UPDATE [dbo].[RefreshTokens] SET
                [RevokedAt] = @RevokedAt,
                [RevokedBy] = @RevokedBy,
                [ReasonRevoked] = @ReasonRevoked,
                [ReplacedByTokenHash] = @ReplacedByTokenHash
            WHERE [Id] = @Id",
            new
            {
                token.Id,
                token.RevokedAt,
                token.RevokedBy,
                token.ReasonRevoked,
                token.ReplacedByTokenHash
            });
    }

    /// <inheritdoc />
    public async Task<RefreshRotationOutcome> TryRotateAsync(
        RefreshToken revokedOld,
        RefreshToken replacement,
        CancellationToken cancellationToken)
    {
        // The factory hands back an OPEN connection; opening it again throws.
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        // The session first (OI-114): its row is held from here to the commit, so an ending
        // either came before and this matches nothing, or waits and finds the replacement.
        if (!await HoldSessionAsync(connection, transaction, replacement, cancellationToken))
        {
            transaction.Rollback();
            return RefreshRotationOutcome.SessionEnded;
        }

        // Revoke only while still live: the [RevokedAt] IS NULL condition is what
        // resolves two concurrent rotations of one token to a single winner.
        var revoked = await connection.ExecuteAsync(
            new CommandDefinition(@"
                UPDATE [dbo].[RefreshTokens] SET
                    [RevokedAt] = @RevokedAt,
                    [RevokedBy] = @RevokedBy,
                    [ReasonRevoked] = @ReasonRevoked,
                    [ReplacedByTokenHash] = @ReplacedByTokenHash
                WHERE [Id] = @Id
                  AND [RevokedAt] IS NULL",
                new
                {
                    revokedOld.Id,
                    revokedOld.RevokedAt,
                    revokedOld.RevokedBy,
                    revokedOld.ReasonRevoked,
                    revokedOld.ReplacedByTokenHash
                },
                transaction,
                cancellationToken: cancellationToken));

        if (revoked != 1)
        {
            // Another request rotated this token first. Nothing of ours may survive.
            transaction.Rollback();
            return RefreshRotationOutcome.AlreadyRevoked;
        }

        // Inside the same transaction: if the insert fails, the disposal of the
        // uncommitted transaction rolls the revocation back and the old token lives.
        await InsertAsync(connection, transaction, replacement, cancellationToken);

        transaction.Commit();
        return RefreshRotationOutcome.Rotated;
    }

    /// <inheritdoc />
    public async Task<bool> TryCreateSiblingAsync(RefreshToken sibling, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        if (!await HoldSessionAsync(connection, transaction, sibling, cancellationToken))
        {
            transaction.Rollback();
            return false;
        }

        await InsertAsync(connection, transaction, sibling, cancellationToken);

        transaction.Commit();
        return true;
    }

    /// <summary>
    /// Records the activity on the session <paramref name="token"/> is written for, and holds its row.
    /// False, with nothing written, when the session has ended, has no row, or is not named.
    /// </summary>
    private static async Task<bool> HoldSessionAsync(
        IDbConnection connection, IDbTransaction transaction, RefreshToken token, CancellationToken cancellationToken) =>
        token.SessionId is { } sessionId
        && await UserSessionRepository.HoldForRefreshAsync(
            connection, transaction, sessionId, token.UserId, token.CreatedAt, token.ExpiresAt, cancellationToken);

    /// <inheritdoc />
    public Task<UserTokenRevocation> RevokeAllForUserAsync(
        Guid userId,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken) =>
        // Under the owner's lock (OI-114): the procedure ends every session of the person, then
        // revokes their tokens. The lock is taken here because its name is written in one place.
        NamedLock.RunForOwnerAsync(
            _connectionFactory,
            userId,
            (connection, transaction) => RevokeAllAsync(
                connection, transaction, userId, revokedBy, reason, cancellationToken),
            cancellationToken);

    /// <inheritdoc />
    public Task<UserTokenRevocation> RevokeAllWithBrowsersAsync(
        Guid userId,
        CredentialHashCandidates? exceptIdpSession,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken) =>
        NamedLock.RunForOwnerAsync(
            _connectionFactory,
            userId,
            async (connection, transaction) =>
            {
                var revoked = await RevokeAllAsync(
                    connection, transaction, userId, revokedBy, reason, cancellationToken);
                await IdpSessionRepository.EndAsync(
                    connection, transaction, userId, exceptIdpSession, cancellationToken);
                return revoked;
            },
            cancellationToken);

    private static async Task<UserTokenRevocation> RevokeAllAsync(
        IDbConnection connection,
        IDbTransaction transaction,
        Guid userId,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken)
    {
        using var results = await connection.QueryMultipleAsync(new CommandDefinition(
            "EXEC [dbo].[sp_RevokeAllUserTokens] @UserId, @RevokedBy, @ReasonRevoked",
            new
            {
                UserId = userId,
                RevokedBy = revokedBy,
                // The procedure writes it on the sessions too, whose column is the narrower one.
                ReasonRevoked = ColumnText.Truncate(reason, EndReasonMaxLength)
            },
            transaction,
            cancellationToken: cancellationToken));

        var liveTokenCount = await results.ReadSingleAsync<int>();

        // The ended sessions are the procedure's second result (OI-155 PR B2), read only when
        // it is there: the procedure of an older database returns the count alone, and its
        // sessions then go untold, as before.
        IEnumerable<EndedSessionRow> rows = results.IsConsumed
            ? []
            : await results.ReadAsync<EndedSessionRow>();

        return new UserTokenRevocation(
            liveTokenCount,
            SessionEnded.EachOnce(rows.Select(row => new SessionEnded(row.SessionId, row.ApplicationId))));
    }

    private sealed record EndedSessionRow
    {
        public Guid SessionId { get; init; }
        public Guid? ApplicationId { get; init; }
    }

    /// <inheritdoc />
    public async Task RevokeByDeviceAsync(
        Guid userId,
        string deviceInfo,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(@"
            UPDATE t SET
                [RevokedAt] = GETUTCDATE(),
                [RevokedBy] = @RevokedBy,
                [ReasonRevoked] = @ReasonRevoked
            FROM [dbo].[RefreshTokens] t WITH (FORCESEEK ([IX_RefreshTokens_UserId] ([UserId])))
            WHERE t.[UserId] = @UserId
              AND t.[DeviceInfo] = @DeviceInfo
              AND t.[RevokedAt] IS NULL",
            new
            {
                UserId = userId,
                DeviceInfo = deviceInfo,
                RevokedBy = revokedBy,
                ReasonRevoked = reason
            });
    }

    // Every statement that revokes a person's tokens takes the token's row first and its index entries after
    // it (OI-114): a rotation and the procedure of RevokeAllForUserAsync do. One that found the row through the
    // session's index would hold that entry and wait for the row, while the other holds the row and waits for
    // the entry. So the session's tokens are only listed first, and then taken by their id. The list is read
    // without locks, since the database looks at the row behind every entry even here, and a plain read holds
    // the entry while it waits for that row. It says where to look and decides nothing: the second statement
    // reads each row again. None is born in between, for a token is written only while its session's row is live
    // and the row has ended; and one the list missed would still be refused, for the same reason.
    private const string RevokeBySessionSql = @"
            DECLARE @Left TABLE ([Id] UNIQUEIDENTIFIER NOT NULL PRIMARY KEY);

            INSERT INTO @Left ([Id])
            SELECT [Id]
            FROM [dbo].[RefreshTokens] WITH (READUNCOMMITTED)
            WHERE [SessionId] = @SessionId
              AND [RevokedAt] IS NULL;

            UPDATE t SET
                [RevokedAt] = GETUTCDATE(),
                [RevokedBy] = @RevokedBy,
                [ReasonRevoked] = @ReasonRevoked
            FROM @Left l
            JOIN [dbo].[RefreshTokens] t WITH (FORCESEEK ([PK_RefreshTokens] ([Id]))) ON t.[Id] = l.[Id]
            WHERE t.[RevokedAt] IS NULL;";

    /// <inheritdoc />
    public async Task RevokeBySessionIdAsync(
        Guid sessionId,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(
            RevokeBySessionSql,
            new
            {
                SessionId = sessionId,
                RevokedBy = revokedBy,
                ReasonRevoked = ColumnText.Truncate(reason, ReasonRevokedMaxLength)
            });
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> RevokeAllForApplicationAsync(
        Guid applicationId,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Scoped by ApplicationId, so platform tokens (null) and tokens for
        // other applications survive: switching one application off must not
        // sign anyone out of the rest. Listed, then taken by their id, for the
        // reason of RevokeBySessionSql: a revocation removes the entry of the
        // application's index too. OUTPUT names the session of every token
        // this statement revoked, so the caller can blacklist sessions whose
        // row the expiry sweep already ended, or that never had one.
        var sessions = await connection.QueryAsync<Guid?>(@"
            DECLARE @Left TABLE ([Id] UNIQUEIDENTIFIER NOT NULL PRIMARY KEY);

            INSERT INTO @Left ([Id])
            SELECT [Id]
            FROM [dbo].[RefreshTokens] WITH (READUNCOMMITTED)
            WHERE [ApplicationId] = @ApplicationId
              AND [RevokedAt] IS NULL;

            UPDATE t SET
                [RevokedAt] = GETUTCDATE(),
                [RevokedBy] = @RevokedBy,
                [ReasonRevoked] = @ReasonRevoked
            OUTPUT inserted.[SessionId]
            FROM @Left l
            JOIN [dbo].[RefreshTokens] t WITH (FORCESEEK ([PK_RefreshTokens] ([Id]))) ON t.[Id] = l.[Id]
            WHERE t.[RevokedAt] IS NULL;",
            new
            {
                ApplicationId = applicationId,
                RevokedBy = revokedBy,
                ReasonRevoked = reason
            });

        return DistinctSessions(sessions);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> RevokeForUserAndApplicationAsync(
        Guid userId,
        Guid applicationId,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // By the person, not by the application: see RevokeBySessionSql.
        var sessions = await connection.QueryAsync<Guid?>(@"
            UPDATE t SET
                [RevokedAt] = GETUTCDATE(),
                [RevokedBy] = @RevokedBy,
                [ReasonRevoked] = @ReasonRevoked
            OUTPUT inserted.[SessionId]
            FROM [dbo].[RefreshTokens] t WITH (FORCESEEK ([IX_RefreshTokens_UserId] ([UserId])))
            WHERE t.[UserId] = @UserId
              AND t.[ApplicationId] = @ApplicationId
              AND t.[RevokedAt] IS NULL",
            new
            {
                UserId = userId,
                ApplicationId = applicationId,
                RevokedBy = revokedBy,
                ReasonRevoked = reason
            });

        return DistinctSessions(sessions);
    }

    /// <inheritdoc />
    public async Task<bool> HasLiveTokenInSessionAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.ExecuteScalarAsync<bool>(@"
            SELECT CASE WHEN EXISTS (
                SELECT 1
                FROM [dbo].[RefreshTokens]
                WHERE [SessionId] = @SessionId
                  AND [RevokedAt] IS NULL
                  AND [ExpiresAt] > GETUTCDATE()
            ) THEN CAST(1 AS BIT) ELSE CAST(0 AS BIT) END",
            new { SessionId = sessionId });
    }

    /// <inheritdoc />
    public async Task<int> RelinkIdpSessionAsync(
        Guid userId, Guid fromIdpSessionId, Guid toIdpSessionId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // The user filter is the guard: a session another person's sign-in
        // replaces keeps its chains where they are, and they end with it. By the
        // person's index, which no revocation changes: see RevokeBySessionSql.
        return await connection.ExecuteAsync(@"
            UPDATE t SET
                [IdpSessionId] = @ToIdpSessionId
            FROM [dbo].[RefreshTokens] t WITH (FORCESEEK ([IX_RefreshTokens_UserId] ([UserId])))
            WHERE t.[UserId] = @UserId
              AND t.[IdpSessionId] = @FromIdpSessionId
              AND t.[RevokedAt] IS NULL",
            new { UserId = userId, FromIdpSessionId = fromIdpSessionId, ToIdpSessionId = toIdpSessionId });
    }

    /// <inheritdoc />
    public async Task<int> RelinkApplicationChainsAsync(
        Guid userId, Guid fromIdpSessionId, Guid toIdpSessionId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // As RelinkIdpSessionAsync, narrowed to applications' chains: a platform app's own
        // sign-in ends with its IdP session (OI-154), so it never moves from one that is over.
        return await connection.ExecuteAsync(@"
            UPDATE t SET
                [IdpSessionId] = @ToIdpSessionId
            FROM [dbo].[RefreshTokens] t WITH (FORCESEEK ([IX_RefreshTokens_UserId] ([UserId])))
            WHERE t.[UserId] = @UserId
              AND t.[IdpSessionId] = @FromIdpSessionId
              AND t.[ApplicationId] IS NOT NULL
              AND t.[RevokedAt] IS NULL",
            new { UserId = userId, FromIdpSessionId = fromIdpSessionId, ToIdpSessionId = toIdpSessionId });
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RefreshToken>> GetLiveByIdpSessionAsync(
        Guid userId, Guid idpSessionId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Seeks IX_RefreshTokens_UserId; a person holds few tokens, so the IdP session filter
        // needs no index of its own.
        var dtos = await connection.QueryAsync<RefreshTokenDto>(@"
            SELECT * FROM [dbo].[RefreshTokens]
            WHERE [UserId] = @UserId
              AND [IdpSessionId] = @IdpSessionId
              AND [RevokedAt] IS NULL",
            new { UserId = userId, IdpSessionId = idpSessionId });

        return dtos.Select(dto => dto.ToEntity()).ToList();
    }

    /// <summary>
    /// The stored binding flag (OI-171): 1 for a bound token, NULL for an unbound one, so an
    /// unbound token's row looks exactly like a row written before the column.
    /// </summary>
    private static bool? BoundFlag(RefreshToken token) => token.RequiresClientAuthentication ? true : null;

    /// <summary>The session ids a revocation's OUTPUT named, each once; session-less tokens name none.</summary>
    private static IReadOnlyList<Guid> DistinctSessions(IEnumerable<Guid?> sessions) =>
        sessions.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList().AsReadOnly();

    /// <inheritdoc />
    public async Task<IReadOnlyList<RefreshToken>> GetActiveTokensForUserAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dtos = await connection.QueryAsync<RefreshTokenDto>(@"
            SELECT * FROM [dbo].[RefreshTokens]
            WHERE [UserId] = @UserId
              AND [RevokedAt] IS NULL
              AND [ExpiresAt] > GETUTCDATE()
            ORDER BY [CreatedAt] DESC",
            new { UserId = userId });

        return dtos.Select(dto => dto.ToEntity()).ToList();
    }

    /// <inheritdoc />
    public async Task<int> CleanupExpiredAsync(
        DateTime olderThanUtc, int batchSize, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var deleted = await connection.ExecuteAsync(@"
            DELETE TOP (@BatchSize) FROM [dbo].[RefreshTokens]
            WHERE [RevokedAt] IS NOT NULL AND [RevokedAt] < @OlderThan",
            new { OlderThan = olderThanUtc, BatchSize = batchSize });

        // Never revoked, so an act of their person still takes them: the sweep yields
        // to it (OI-114), and runs again at its next round.
        deleted += await connection.ExecuteAsync(@"
            SET DEADLOCK_PRIORITY LOW;
            DELETE TOP (@BatchSize) FROM [dbo].[RefreshTokens]
            WHERE [RevokedAt] IS NULL AND [ExpiresAt] < @OlderThan",
            new { OlderThan = olderThanUtc, BatchSize = batchSize });

        return deleted;
    }

    private record RefreshTokenDto
    {
        public Guid Id { get; init; }
        public Guid UserId { get; init; }
        public string TokenHash { get; init; } = string.Empty;
        public string JwtId { get; init; } = string.Empty;
        public Guid? SessionId { get; init; }
        public Guid? ApplicationId { get; init; }
        public string? DeviceInfo { get; init; }
        public string? IpAddress { get; init; }
        public DateTime CreatedAt { get; init; }
        public DateTime ExpiresAt { get; init; }
        public DateTime? RevokedAt { get; init; }
        public Guid? RevokedBy { get; init; }
        public string? ReplacedByTokenHash { get; init; }
        public string? ReasonRevoked { get; init; }
        public string? Scope { get; init; }
        public Guid? IdpSessionId { get; init; }
        public bool? RequiresClientAuthentication { get; init; }

        public RefreshToken ToEntity() => new(
            Id,
            UserId,
            TokenHash,
            JwtId,
            SessionId,
            ApplicationId,
            DeviceInfo,
            IpAddress,
            CreatedAt,
            ExpiresAt,
            RevokedAt,
            RevokedBy,
            ReplacedByTokenHash,
            ReasonRevoked,
            Scope,
            IdpSessionId,
            RequiresClientAuthentication == true);
    }
}
