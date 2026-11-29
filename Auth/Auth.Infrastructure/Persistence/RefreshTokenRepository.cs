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

    /// <inheritdoc />
    public async Task<RefreshToken> CreateAsync(RefreshToken token, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Positional: @IdpSessionId then @RequiresClientAuthentication are the procedure's
        // last parameters, so they go last, in that order.
        await connection.ExecuteAsync(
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
            });

        return token;
    }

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
    public async Task<bool> TryRotateAsync(
        RefreshToken revokedOld,
        RefreshToken replacement,
        CancellationToken cancellationToken)
    {
        // The factory hands back an OPEN connection; opening it again throws.
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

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
            return false;
        }

        // Inside the same transaction: if the insert fails, the disposal of the
        // uncommitted transaction rolls the revocation back and the old token lives.
        await connection.ExecuteAsync(
            new CommandDefinition(
                "EXEC [dbo].[sp_CreateRefreshToken] @UserId, @TokenHash, @JwtId, @ApplicationId, @DeviceInfo, @IpAddress, @ExpiresAt, @SessionId, @Scope, @IdpSessionId, @RequiresClientAuthentication",
                new
                {
                    replacement.UserId,
                    replacement.TokenHash,
                    replacement.JwtId,
                    replacement.ApplicationId,
                    replacement.DeviceInfo,
                    replacement.IpAddress,
                    replacement.ExpiresAt,
                    replacement.SessionId,
                    replacement.Scope,
                    replacement.IdpSessionId,
                    RequiresClientAuthentication = BoundFlag(replacement)
                },
                transaction,
                cancellationToken: cancellationToken));

        transaction.Commit();
        return true;
    }

    /// <inheritdoc />
    public async Task<UserTokenRevocation> RevokeAllForUserAsync(
        Guid userId,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        using var results = await connection.QueryMultipleAsync(
            "EXEC [dbo].[sp_RevokeAllUserTokens] @UserId, @RevokedBy, @ReasonRevoked",
            new
            {
                UserId = userId,
                RevokedBy = revokedBy,
                ReasonRevoked = reason
            });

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
            UPDATE [dbo].[RefreshTokens] SET
                [RevokedAt] = GETUTCDATE(),
                [RevokedBy] = @RevokedBy,
                [ReasonRevoked] = @ReasonRevoked
            WHERE [UserId] = @UserId
              AND [DeviceInfo] = @DeviceInfo
              AND [RevokedAt] IS NULL",
            new
            {
                UserId = userId,
                DeviceInfo = deviceInfo,
                RevokedBy = revokedBy,
                ReasonRevoked = reason
            });
    }

    /// <inheritdoc />
    public async Task RevokeBySessionIdAsync(
        Guid sessionId,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(@"
            UPDATE [dbo].[RefreshTokens] SET
                [RevokedAt] = GETUTCDATE(),
                [RevokedBy] = @RevokedBy,
                [ReasonRevoked] = @ReasonRevoked
            WHERE [SessionId] = @SessionId
              AND [RevokedAt] IS NULL",
            new
            {
                SessionId = sessionId,
                RevokedBy = revokedBy,
                ReasonRevoked = reason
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
        // sign anyone out of the rest. OUTPUT names the session of every token
        // this statement revoked, so the caller can blacklist sessions whose
        // row the expiry sweep already ended, or that never had one.
        var sessions = await connection.QueryAsync<Guid?>(@"
            UPDATE [dbo].[RefreshTokens] SET
                [RevokedAt] = GETUTCDATE(),
                [RevokedBy] = @RevokedBy,
                [ReasonRevoked] = @ReasonRevoked
            OUTPUT inserted.[SessionId]
            WHERE [ApplicationId] = @ApplicationId
              AND [RevokedAt] IS NULL",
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

        var sessions = await connection.QueryAsync<Guid?>(@"
            UPDATE [dbo].[RefreshTokens] SET
                [RevokedAt] = GETUTCDATE(),
                [RevokedBy] = @RevokedBy,
                [ReasonRevoked] = @ReasonRevoked
            OUTPUT inserted.[SessionId]
            WHERE [UserId] = @UserId
              AND [ApplicationId] = @ApplicationId
              AND [RevokedAt] IS NULL",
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
        // replaces keeps its chains where they are, and they end with it.
        return await connection.ExecuteAsync(@"
            UPDATE [dbo].[RefreshTokens] SET
                [IdpSessionId] = @ToIdpSessionId
            WHERE [IdpSessionId] = @FromIdpSessionId
              AND [UserId] = @UserId
              AND [RevokedAt] IS NULL",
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
            UPDATE [dbo].[RefreshTokens] SET
                [IdpSessionId] = @ToIdpSessionId
            WHERE [IdpSessionId] = @FromIdpSessionId
              AND [UserId] = @UserId
              AND [ApplicationId] IS NOT NULL
              AND [RevokedAt] IS NULL",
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

        deleted += await connection.ExecuteAsync(@"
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
