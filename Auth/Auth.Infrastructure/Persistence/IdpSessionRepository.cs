using System.Data;
using Auth.Application.Common;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Dapper;
using Auth.Domain.ValueObjects;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the IdP (SSO) session repository.
/// </summary>
public class IdpSessionRepository : IIdpSessionRepository
{
    // IdpSessions.sql: [IpAddress] NVARCHAR(45), [DeviceInfo] NVARCHAR(500), [DeviceId] NVARCHAR(64).
    private const int IpAddressMaxLength = 45;
    private const int DeviceInfoMaxLength = 500;
    private const int DeviceIdMaxLength = 64;

    // One person's live browser sessions, read by the index of the person and always by name (OI-114). It holds
    // live rows alone, so a revocation removes the entry it was found by: every revocation finds its row through
    // that entry, and two of them never hold one each while waiting for the other's.
    private const string ByOwner = "WITH (FORCESEEK ([IX_IdpSessions_UserId] ([UserId])))";

    private readonly IDbConnectionFactory _connectionFactory;

    public IdpSessionRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<IdpSession> CreateAsync(IdpSession session, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(@"
            INSERT INTO [dbo].[IdpSessions] (
                [Id], [UserId], [TokenHash], [ExpiresAt], [RevokedAt],
                [CreatedAt], [IpAddress], [DeviceInfo], [AuthMethods],
                [IsPersistent], [LastActivityAt], [DeviceId]
            ) VALUES (
                @Id, @UserId, @TokenHash, @ExpiresAt, @RevokedAt,
                @CreatedAt, @IpAddress, @DeviceInfo, @AuthMethods,
                @IsPersistent, @LastActivityAt, @DeviceId
            )",
            new
            {
                session.Id,
                session.UserId,
                session.TokenHash,
                session.ExpiresAt,
                session.RevokedAt,
                session.CreatedAt,
                // The address and agent arrive as the client sent them; an uncut one longer
                // than its column failed this insert, and the person signed in without their
                // single sign-on (REVIEW 199 F6). Neither is compared after it is written.
                IpAddress = ColumnText.Truncate(session.IpAddress, IpAddressMaxLength),
                DeviceInfo = ColumnText.Truncate(session.DeviceInfo, DeviceInfoMaxLength),
                session.AuthMethods,
                session.IsPersistent,
                session.LastActivityAt,
                // OI-178. Bounded at the edge too (GetDeviceId); cut here as well, because a
                // failed insert would cost the person their single sign-on without a word.
                DeviceId = ColumnText.Truncate(session.DeviceId, DeviceIdMaxLength)
            });

        return session;
    }

    /// <inheritdoc />
    public async Task<IdpSession?> GetByTokenHashAsync(CredentialHashCandidates candidates, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<IdpSessionDto>(@"
            SELECT
                [Id], [UserId], [TokenHash], [ExpiresAt], [RevokedAt],
                [CreatedAt], [IpAddress], [DeviceInfo],
                [IsPersistent], [LastActivityAt], [DeviceId], [AuthMethods]
            FROM [dbo].[IdpSessions]
            WHERE [TokenHash] IN @Hashes
              AND [RevokedAt] IS NULL",
            new { Hashes = candidates.ValuesFor(CredentialPurpose.IdpSession) });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public async Task<IdpSession?> GetByTokenHashIncludingRevokedAsync(CredentialHashCandidates candidates, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // No [RevokedAt] filter, and IX_IdpSessions_TokenHash has none either (OI-155), so this
        // seeks like the live read above. A cookie token is random, so one row at most has it.
        var dto = await connection.QueryFirstOrDefaultAsync<IdpSessionDto>(@"
            SELECT
                [Id], [UserId], [TokenHash], [ExpiresAt], [RevokedAt],
                [CreatedAt], [IpAddress], [DeviceInfo],
                [IsPersistent], [LastActivityAt], [DeviceId], [AuthMethods]
            FROM [dbo].[IdpSessions]
            WHERE [TokenHash] IN @Hashes",
            new { Hashes = candidates.ValuesFor(CredentialPurpose.IdpSession) });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public async Task<IdpSession?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<IdpSessionDto>(@"
            SELECT
                [Id], [UserId], [TokenHash], [ExpiresAt], [RevokedAt],
                [CreatedAt], [IpAddress], [DeviceInfo],
                [IsPersistent], [LastActivityAt], [DeviceId], [AuthMethods]
            FROM [dbo].[IdpSessions]
            WHERE [Id] = @Id",
            new { Id = id });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public Task UpdateAsync(IdpSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);

        // Under the owner's lock, as every revocation of one of a person's rows (NamedLock).
        return NamedLock.RunForOwnerAsync(
            _connectionFactory,
            session.UserId,
            (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                EndOneSql,
                new { session.Id, session.UserId, session.RevokedAt },
                transaction,
                cancellationToken: cancellationToken)),
            cancellationToken);
    }

    private const string EndOneSql = $@"
            UPDATE t SET
                [RevokedAt] = @RevokedAt
            FROM [dbo].[IdpSessions] t {ByOwner}
            WHERE t.[UserId] = @UserId
              AND t.[Id] = @Id
              AND t.[RevokedAt] IS NULL";

    /// <inheritdoc />
    public async Task<bool> RecordActivityAsync(
        Guid sessionId, DateTime nowUtc, TimeSpan idleLimit, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // One statement, and every condition of the session's validity in it
        // (IdpSession.IsValidAt): the read that came before may be stale, and a
        // session that died idle is revoked only lazily, so a write without them
        // would bring a dead session back. NULL IsPersistent is a browser session.
        var idleMinutes = (int)idleLimit.TotalMinutes;
        var recorded = await connection.ExecuteAsync(@"
            UPDATE [dbo].[IdpSessions] SET
                [LastActivityAt] = @Now
            WHERE [Id] = @Id
              AND [RevokedAt] IS NULL
              AND [ExpiresAt] > @Now
              AND ([IsPersistent] = 1
                   OR @IdleMinutes = 0
                   OR COALESCE([LastActivityAt], [CreatedAt]) > @IdleCutoff)",
            new
            {
                Id = sessionId,
                Now = nowUtc,
                IdleMinutes = idleMinutes,
                IdleCutoff = nowUtc.AddMinutes(-idleMinutes)
            });

        return recorded == 1;
    }

    /// <inheritdoc />
    public async Task<int> EndIdleBrowserSessionsAsync(
        DateTime nowUtc, DateTime lastUsedAtOrBefore, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.ExecuteAsync(
            EndIdleSql, new { Now = nowUtc, IdleCutoff = lastUsedAtOrBefore });
    }

    // The complement of the activity write's idle condition above, for every
    // browser session at once. NULL IsPersistent is a browser session. No owner's
    // lock: these are the sessions of many people. By the same index as every other
    // revocation, so it takes each person's rows in the order their own act does.
    // It yields to people, like the sweeps (OI-114): it runs before the save, so when
    // it loses, the limit is unchanged and the administrator saves again.
    private const string EndIdleSql = @"
            SET DEADLOCK_PRIORITY LOW;
            UPDATE t SET
                [RevokedAt] = @Now
            FROM [dbo].[IdpSessions] t WITH (INDEX ([IX_IdpSessions_UserId]))
            WHERE t.[RevokedAt] IS NULL
              AND ISNULL(t.[IsPersistent], 0) = 0
              AND t.[ExpiresAt] > @Now
              AND COALESCE(t.[LastActivityAt], t.[CreatedAt]) <= @IdleCutoff";

    /// <inheritdoc />
    public Task<int> RevokeAllForUserExceptAsync(
        Guid userId,
        CredentialHashCandidates? except,
        CancellationToken cancellationToken) =>
        NamedLock.RunForOwnerAsync(
            _connectionFactory,
            userId,
            (connection, transaction) => EndAsync(connection, transaction, userId, except, cancellationToken),
            cancellationToken);

    /// <summary>
    /// The same ending inside a transaction that already holds the owner's lock and ends the person's sessions
    /// too (OI-114). Its place there is after <c>UserSessions</c> and <c>RefreshTokens</c>, before <c>Users</c>.
    /// </summary>
    /// <returns>The number of browser sessions this call ended.</returns>
    internal static Task<int> EndAsync(
        IDbConnection connection,
        IDbTransaction transaction,
        Guid userId,
        CredentialHashCandidates? except,
        CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition(
            EndSql,
            new
            {
                UserId = userId,
                HasExcept = except is null ? 0 : 1,
                ExceptHashes = except?.ValuesFor(CredentialPurpose.IdpSession) ?? Array.Empty<string>()
            },
            transaction,
            cancellationToken: cancellationToken));

    // The fingerprint comparison is a plain equality test on values this server
    // computed itself (HMAC-SHA256 of the cookie token), so there is nothing
    // attacker-controlled to time: a caller who guesses wrong simply loses
    // the session they were trying to keep. Every candidate is spared, so the
    // caller's session survives whichever key stored it. With no session to
    // spare the list is empty, which Dapper writes as an empty sub-select: the
    // NOT IN is then never evaluated, because @HasExcept = 0 decides first.
    private const string EndSql = $@"
            UPDATE t SET
                [RevokedAt] = GETUTCDATE()
            FROM [dbo].[IdpSessions] t {ByOwner}
            WHERE t.[UserId] = @UserId
              AND t.[RevokedAt] IS NULL
              AND (@HasExcept = 0 OR t.[TokenHash] NOT IN @ExceptHashes)";

    /// <summary>
    /// Ends the single sign-on of one browser, inside a transaction that already holds the owner's lock and has
    /// ended that browser's sessions (OI-114). A row is the browser's by its own signature, computed as the one of
    /// its session row is (<c>LoginResponseBuilder</c>); that one is a hash, so the choice is made here and not in
    /// SQL. Or by the sign-in: one browser has a signature for each address of the platform it signs in at, and
    /// one single sign-on, which carries the last of them.
    /// </summary>
    /// <param name="deviceHash">Signature of the browser.</param>
    /// <param name="currentSessionId">The session of whoever asks: the single sign-on it came from stays.</param>
    /// <returns>The number of browser sessions this call ended.</returns>
    internal static async Task<int> EndOfBrowserAsync(
        IDbConnection connection,
        IDbTransaction transaction,
        Guid userId,
        string deviceHash,
        Guid? currentSessionId,
        CancellationToken cancellationToken)
    {
        var live = await connection.QueryAsync<BrowserDto>(new CommandDefinition(
            LiveBrowsersSql,
            new { UserId = userId, DeviceHash = deviceHash, CurrentSessionId = currentSessionId },
            transaction,
            cancellationToken: cancellationToken));

        var ids = live
            .Where(browser => !browser.IsCurrent && (browser.SignedInHere || browser.Signature() == deviceHash))
            .Select(browser => browser.Id)
            .ToList();

        return ids.Count == 0
            ? 0
            : await connection.ExecuteAsync(new CommandDefinition(
                EndTheseSql, new { UserId = userId, Ids = ids }, transaction, cancellationToken: cancellationToken));
    }

    // [SignedInHere]: a sign-in of the platform itself (no application) with this signature opened the row, or came
    // before it in the same browser and was moved to it (ReplaceIdpSessionAsync). An application's sign-in does not
    // count: it can run somewhere else than the browser its code came from. In whatever state the token is, since the
    // browser's sessions may have ended long before it is forgotten. The tokens and their sessions are read without
    // locks, as in RevokeBySessionSql: a refresh changes neither the link nor the signature.
    private const string LiveBrowsersSql = $@"
            SELECT
                i.[Id], i.[DeviceId], i.[DeviceInfo],
                CAST(CASE WHEN EXISTS (
                    SELECT 1
                    FROM [dbo].[RefreshTokens] t WITH (READUNCOMMITTED, FORCESEEK ([IX_RefreshTokens_UserId] ([UserId])))
                    INNER JOIN [dbo].[UserSessions] s WITH (READUNCOMMITTED) ON s.[Id] = t.[SessionId]
                    WHERE t.[UserId] = @UserId
                      AND t.[IdpSessionId] = i.[Id]
                      AND t.[ApplicationId] IS NULL
                      AND s.[DeviceHash] = @DeviceHash
                ) THEN 1 ELSE 0 END AS BIT) AS [SignedInHere],
                CAST(CASE WHEN EXISTS (
                    SELECT 1
                    FROM [dbo].[RefreshTokens] t WITH (READUNCOMMITTED, FORCESEEK ([IX_RefreshTokens_UserId] ([UserId])))
                    WHERE t.[UserId] = @UserId
                      AND t.[IdpSessionId] = i.[Id]
                      AND t.[SessionId] = @CurrentSessionId
                ) THEN 1 ELSE 0 END AS BIT) AS [IsCurrent]
            FROM [dbo].[IdpSessions] i {ByOwner}
            WHERE i.[UserId] = @UserId
              AND i.[RevokedAt] IS NULL";

    private const string EndTheseSql = $@"
            UPDATE t SET
                [RevokedAt] = GETUTCDATE()
            FROM [dbo].[IdpSessions] t {ByOwner}
            WHERE t.[UserId] = @UserId
              AND t.[Id] IN @Ids
              AND t.[RevokedAt] IS NULL";

    /// <inheritdoc />
    public async Task<int> CleanupExpiredAsync(
        DateTime olderThanUtc, int batchSize, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var deleted = await connection.ExecuteAsync(@"
            DELETE TOP (@BatchSize) FROM [dbo].[IdpSessions]
            WHERE [RevokedAt] IS NOT NULL AND [RevokedAt] < @OlderThan",
            new { OlderThan = olderThanUtc, BatchSize = batchSize });

        // These are still among the person's live entries, which an act of theirs takes
        // too: the sweep yields to it (OI-114), and runs again at its next round.
        deleted += await connection.ExecuteAsync(@"
            SET DEADLOCK_PRIORITY LOW;
            DELETE TOP (@BatchSize) FROM [dbo].[IdpSessions]
            WHERE [RevokedAt] IS NULL AND [ExpiresAt] < @OlderThan",
            new { OlderThan = olderThanUtc, BatchSize = batchSize });

        return deleted;
    }

    // What says whose browser a live row is
    private record BrowserDto
    {
        public Guid Id { get; init; }
        public string? DeviceId { get; init; }
        public string? DeviceInfo { get; init; }
        public bool SignedInHere { get; init; }
        public bool IsCurrent { get; init; }

        public string Signature()
        {
            var agent = UserAgentParser.Parse(DeviceInfo);
            return UserKnownDevice.ComputeHash(DeviceId, agent.Browser, agent.Os);
        }
    }

    // Internal DTO for mapping from database
    private record IdpSessionDto
    {
        public Guid Id { get; init; }
        public Guid UserId { get; init; }
        public string TokenHash { get; init; } = string.Empty;
        public DateTime ExpiresAt { get; init; }
        public DateTime? RevokedAt { get; init; }
        public DateTime CreatedAt { get; init; }
        public string? IpAddress { get; init; }
        public string? DeviceInfo { get; init; }
        public bool? IsPersistent { get; init; }
        public DateTime? LastActivityAt { get; init; }
        public string? DeviceId { get; init; }
        public int? AuthMethods { get; init; }

        // NULL IsPersistent is a row recorded before the column existed: a
        // browser session, so it idles out like a new unticked sign-in.
        public IdpSession ToEntity() => new(
            Id,
            UserId,
            TokenHash,
            CreatedAt,
            ExpiresAt,
            RevokedAt,
            IpAddress,
            DeviceInfo,
            IsPersistent ?? false,
            LastActivityAt,
            DeviceId,
            AuthMethods);
    }
}
