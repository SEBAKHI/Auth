using System.Data;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Dapper;
using ErrorOr;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the user session repository.
/// </summary>
public class UserSessionRepository : IUserSessionRepository
{
    private readonly IDbConnectionFactory _connectionFactory;

    // Mirrors the column widths in UserSessions.sql.
    private const int IpAddressMaxLength = 45;
    private const int LocationMaxLength = 200;
    private const int UserAgentMaxLength = 500;
    private const int DeviceNameMaxLength = 100;
    private const int DeviceIdMaxLength = 64;
    private const int EndReasonMaxLength = 100;

    // One person's live sessions, read by the index of the person and always by name (OI-114). Left to
    // choose, the database may read them by the index of the application or of the expiry, where everyone's
    // sessions are, and an act of one person then waits for a row of another. The index holds live rows
    // alone, so every statement that names it says [EndedAt] IS NULL.
    private const string ByOwner = "WITH (FORCESEEK ([IX_UserSessions_UserId] ([UserId])))";

    // SQL SELECT clause with column aliases for direct entity mapping.
    // Only genuinely differently-named columns are aliased; every device column
    // maps to the property of the same name. [DeviceType] used to be aliased to
    // [DeviceName], which made the entity's DeviceName always null and its
    // DeviceType unreadable — two properties fed by one column that held neither.
    private const string SelectColumns = @"
        [Id],
        [UserId],
        [ApplicationId],
        [SessionToken] AS [SessionTokenHash],
        [IpAddress],
        [UserAgent],
        -- Rows written before the column was populated hold NULL, and the entity
        -- maps this to a non-nullable enum; 'unknown' is the member that means
        -- exactly that.
        COALESCE([DeviceType], 'unknown') AS [DeviceType],
        [DeviceName],
        [DeviceId],
        [DeviceHash],
        [Location],
        [StartedAt] AS [CreatedAt],
        [LastActivityAt],
        [ExpiresAt],
        [EndedAt] AS [TerminatedAt],
        [EndReason] AS [TerminationReason],
        [AuthMethods],
        CAST(CASE WHEN [EndedAt] IS NULL THEN 1 ELSE 0 END AS BIT) AS [IsActive]";

    // The same projection against OUTPUT's post-update image. An OUTPUT clause
    // cannot use unqualified column names, so this cannot simply reuse
    // SelectColumns. Reading `inserted` rather than `deleted` is what makes the
    // returned entities describe the session as it now is — ended, with the
    // reason set — instead of the live row the statement just replaced.
    private const string OutputInsertedColumns = @"
        inserted.[Id],
        inserted.[UserId],
        inserted.[ApplicationId],
        inserted.[SessionToken] AS [SessionTokenHash],
        inserted.[IpAddress],
        inserted.[UserAgent],
        COALESCE(inserted.[DeviceType], 'unknown') AS [DeviceType],
        inserted.[DeviceName],
        inserted.[DeviceId],
        inserted.[DeviceHash],
        inserted.[Location],
        inserted.[StartedAt] AS [CreatedAt],
        inserted.[LastActivityAt],
        inserted.[ExpiresAt],
        inserted.[EndedAt] AS [TerminatedAt],
        inserted.[EndReason] AS [TerminationReason],
        inserted.[AuthMethods],
        CAST(CASE WHEN inserted.[EndedAt] IS NULL THEN 1 ELSE 0 END AS BIT) AS [IsActive]";

    // Apart from SelectColumns on purpose, which serves every session read: an API that reaches a
    // database without these columns then fails on the one change that asked, never on a sign-in.
    internal const string GetLastProofSql = @"
            SELECT [LastProofAt], [LastProofMethods]
            FROM [dbo].[UserSessions]
            WHERE [Id] = @Id
              AND [LastProofAt] IS NOT NULL";

    public UserSessionRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<UserSession?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.QueryFirstOrDefaultAsync<UserSession>($@"
            SELECT {SelectColumns}
            FROM [dbo].[UserSessions]
            WHERE [Id] = @Id",
            new { Id = id });
    }

    /// <inheritdoc />
    public async Task<SessionProof?> GetLastProofAsync(Guid id, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var row = await connection.QueryFirstOrDefaultAsync<SessionProofRow>(new CommandDefinition(
            GetLastProofSql, new { Id = id }, cancellationToken: cancellationToken));

        return row is null
            ? null
            : new SessionProof(row.LastProofAt, AuthenticationMethods.FromStored(row.LastProofMethods));
    }

    /// <inheritdoc />
    public async Task<UserSession?> GetByTokenHashAsync(string tokenHash, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.QueryFirstOrDefaultAsync<UserSession>($@"
            SELECT {SelectColumns}
            FROM [dbo].[UserSessions]
            WHERE [SessionToken] = @SessionToken",
            new { SessionToken = tokenHash });
    }

    /// <inheritdoc />
    public Task<ErrorOr<Success>> CreateWithFirstTokenAsync(
        UserSession session,
        RefreshToken firstToken,
        SignInPremise premise,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(firstToken);
        ArgumentNullException.ThrowIfNull(premise);

        return NamedLock.DecideForOwnerAsync(
            _connectionFactory,
            session.UserId,
            async (connection, transaction) =>
            {
                var verdict = await AccountLook.JudgeAsync(
                    connection, transaction, session.UserId, premise, cancellationToken);
                if (verdict.IsError)
                {
                    return verdict;
                }

                await InsertAsync(connection, transaction, session, cancellationToken);
                await RefreshTokenRepository.InsertAsync(connection, transaction, firstToken, cancellationToken);

                return verdict;
            },
            cancellationToken);
    }

    // Every text is cut to its column: a longer one would fail the statement, and the sign-in with it.
    private static Task InsertAsync(
        IDbConnection connection, IDbTransaction transaction, UserSession session, CancellationToken cancellationToken) =>
        // Map entity properties to database column names
        connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO [dbo].[UserSessions] (
                [Id], [UserId], [ApplicationId], [SessionToken],
                [IpAddress], [UserAgent], [DeviceType], [Location],
                [StartedAt], [LastActivityAt], [ExpiresAt],
                [EndedAt], [EndReason],
                [DeviceName], [DeviceId], [DeviceHash], [AuthMethods]
            ) VALUES (
                @Id, @UserId, @ApplicationId, @SessionTokenHash,
                @IpAddress, @UserAgent, @DeviceType, @Location,
                @CreatedAt, @LastActivityAt, @ExpiresAt,
                @TerminatedAt, @TerminationReason,
                @DeviceName, @DeviceId, @DeviceHash, @AuthMethods
            )",
            new
            {
                session.Id,
                session.UserId,
                session.ApplicationId,
                session.SessionTokenHash,
                IpAddress = ColumnText.Truncate(session.IpAddress, IpAddressMaxLength),
                UserAgent = ColumnText.Truncate(session.UserAgent, UserAgentMaxLength),
                // Dapper sends an enum as its numeric value; the column holds the
                // documented lowercase vocabulary, which is what the member names
                // lowercase to.
                DeviceType = session.DeviceType.ToString().ToLowerInvariant(),
                Location = ColumnText.Truncate(session.Location, LocationMaxLength),
                session.CreatedAt,
                session.LastActivityAt,
                session.ExpiresAt,
                session.TerminatedAt,
                session.TerminationReason,
                DeviceName = ColumnText.Truncate(session.DeviceName, DeviceNameMaxLength),
                DeviceId = ColumnText.Truncate(session.DeviceId, DeviceIdMaxLength),
                session.DeviceHash,
                session.AuthMethods
            },
            transaction,
            cancellationToken: cancellationToken));

    // [EndedAt] IS NULL: a session that has ended stays ended, and no refresh is answered for it.
    // The CASE: the expiry only ever moves forward.
    internal const string TouchOnRefreshSql = @"
            UPDATE [dbo].[UserSessions] SET
                [LastActivityAt] = @Now,
                [ExpiresAt] = CASE WHEN @ExpiresAt > [ExpiresAt] THEN @ExpiresAt ELSE [ExpiresAt] END
            WHERE [Id] = @SessionId
              AND [UserId] = @UserId
              AND [EndedAt] IS NULL";

    /// <summary>
    /// The same write inside the caller's transaction, which then holds the session's row until it ends:
    /// the check, the lock and the activity are one statement.
    /// </summary>
    internal static async Task<bool> HoldForRefreshAsync(
        IDbConnection connection,
        IDbTransaction? transaction,
        Guid sessionId,
        Guid userId,
        DateTime now,
        DateTime expiresAt,
        CancellationToken cancellationToken) =>
        await connection.ExecuteAsync(new CommandDefinition(
            TouchOnRefreshSql,
            new { SessionId = sessionId, UserId = userId, Now = now, ExpiresAt = expiresAt },
            transaction,
            cancellationToken: cancellationToken)) == 1;

    /// <inheritdoc />
    public async Task<bool> TouchOnRefreshAsync(
        Guid sessionId,
        Guid userId,
        DateTime now,
        DateTime expiresAt,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await HoldForRefreshAsync(
            connection, transaction: null, sessionId, userId, now, expiresAt, cancellationToken);
    }

    // Column names are the real table columns ([StartedAt]), not the SELECT
    // aliases, to stay unambiguous.
    private static readonly IReadOnlyDictionary<string, string[]> SortColumns = SortSql.Map(
        (SortFields.Sessions.CreatedAt, ["[StartedAt]"]),
        (SortFields.Sessions.LastActivityAt, ["[LastActivityAt]"]),
        (SortFields.Sessions.ExpiresAt, ["[ExpiresAt]"]),
        (SortFields.Sessions.IpAddress, ["[IpAddress]"]),
        (SortFields.Sessions.UserAgent, ["[UserAgent]"]),
        (SortFields.Sessions.DeviceName, ["[DeviceName]"]),
        (SortFields.Sessions.Location, ["[Location]"]));

    /// <inheritdoc />
    public async Task<IReadOnlyList<UserSession>> GetActiveSessionsForUserAsync(
        Guid userId,
        string? sortBy,
        SortDirection sortDirection,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var orderBy = SortSql.OrderBy(
            SortColumns, sortBy, sortDirection, "[LastActivityAt] DESC", "[Id]");
        var sessions = await connection.QueryAsync<UserSession>($@"
            SELECT {SelectColumns}
            FROM [dbo].[UserSessions] {ByOwner}
            WHERE [UserId] = @UserId
              AND [EndedAt] IS NULL
              AND [ExpiresAt] > GETUTCDATE()
            ORDER BY {orderBy}",
            new { UserId = userId });

        return sessions.ToList().AsReadOnly();
    }

    /// <inheritdoc />
    public async Task<ActiveSessionPressure> GetActiveSessionPressureAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Same predicate as GetActiveSessionsForUserAsync, and the same index. Aggregating in SQL rather than materialising the
        // list keeps the deny check off the row-mapping path it never needs, and
        // MIN rides along on the pass COUNT already makes.
        return await connection.QuerySingleAsync<ActiveSessionPressure>($@"
            SELECT COUNT(*) AS [Count], MIN([ExpiresAt]) AS [EarliestExpiry]
            FROM [dbo].[UserSessions] {ByOwner}
            WHERE [UserId] = @UserId
              AND [EndedAt] IS NULL
              AND [ExpiresAt] > GETUTCDATE()",
            new { UserId = userId });
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UserSession>> TerminateBeyondLimitAsync(
        Guid userId,
        int keepNewest,
        string reason,
        CancellationToken cancellationToken)
    {
        if (keepNewest <= 0)
        {
            // 0 is "unlimited", and a negative rank window would end every
            // session the user has — the caller's misconfiguration must not
            // become a mass sign-out.
            return [];
        }

        // One statement, not a read followed by a write. Two sign-ins landing
        // together each insert their row and then run this, one after the other
        // under the owner's lock, and OUTPUT reports only the rows this
        // execution actually changed. That is what stops the same eviction being
        // counted — and emailed — twice.
        //
        // [Id] breaks ties so the ranking is deterministic when two sessions
        // share a LastActivityAt to the tick, which they do when a client opens
        // two of them in the same request.
        return await EndAsync<UserSession>(userId, $@"
            WITH [ranked] AS (
                SELECT
                    [Id],
                    ROW_NUMBER() OVER (
                        ORDER BY [LastActivityAt] DESC, [StartedAt] DESC, [Id]) AS [rn]
                FROM [dbo].[UserSessions] {ByOwner}
                WHERE [UserId] = @UserId
                  AND [EndedAt] IS NULL
                  AND [ExpiresAt] > GETUTCDATE()
            )
            UPDATE [s] SET
                [EndedAt] = GETUTCDATE(),
                [EndReason] = @Reason
            OUTPUT {OutputInsertedColumns}
            FROM [dbo].[UserSessions] [s] {ByOwner}
            INNER JOIN [ranked] [r] ON [r].[Id] = [s].[Id]
            WHERE [s].[UserId] = @UserId
              AND [r].[rn] > @KeepNewest
              AND [s].[EndedAt] IS NULL",
            new { UserId = userId, KeepNewest = keepNewest, Reason = EndReason(reason) },
            cancellationToken);
    }

    private const string EndAllSql = $@"
            UPDATE t SET
                [EndedAt] = GETUTCDATE(),
                [EndReason] = @Reason
            OUTPUT {OutputInsertedColumns}
            FROM [dbo].[UserSessions] t {ByOwner}
            WHERE t.[UserId] = @UserId
              AND t.[EndedAt] IS NULL";

    private const string EndOthersSql = $@"{EndAllSql}
              AND t.[Id] <> @ExceptSessionId";

    private const string EndBrowserSql = $@"{EndAllSql}
              AND t.[DeviceHash] = @DeviceHash";

    // The sessions no browser's single sign-on ends: a phone app's, whose tokens name the session itself in
    // the IdP session's place (ADR 0010, RefreshToken.HasFixedEnd). The tokens are read without locks, as in
    // IdpSessionRepository's LiveBrowsersSql: a refresh copies the link and never changes it.
    internal const string EndTiedToNoBrowserSql = $@"{EndAllSql}
              AND EXISTS (
                    SELECT 1
                    FROM [dbo].[RefreshTokens] rt WITH (READUNCOMMITTED, FORCESEEK ([IX_RefreshTokens_UserId] ([UserId])))
                    WHERE rt.[UserId] = @UserId
                      AND rt.[SessionId] = t.[Id]
                      AND rt.[IdpSessionId] = t.[Id])";

    // By the owner, not by the id alone: a statement that finds the row by its id takes the row and then
    // its entry in the owner's index, and the endings above take the two the other way round.
    private const string EndOneSql = $@"
            UPDATE t SET
                [EndedAt] = GETUTCDATE(),
                [EndReason] = @Reason
            OUTPUT inserted.[Id]
            FROM [dbo].[UserSessions] t {ByOwner}
            WHERE t.[UserId] = @UserId
              AND t.[Id] = @SessionId
              AND t.[EndedAt] IS NULL";

    /// <inheritdoc />
    public Task<IReadOnlyList<UserSession>> TerminateAllForUserAsync(
        Guid userId,
        string reason,
        CancellationToken cancellationToken) =>
        EndAsync<UserSession>(
            userId, EndAllSql, new { UserId = userId, Reason = EndReason(reason) }, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<UserSession>> TerminateOtherSessionsAsync(
        Guid userId,
        Guid exceptSessionId,
        string reason,
        CancellationToken cancellationToken) =>
        EndAsync<UserSession>(
            userId,
            EndOthersSql,
            new { UserId = userId, ExceptSessionId = exceptSessionId, Reason = EndReason(reason) },
            cancellationToken);

    /// <inheritdoc />
    public async Task<bool> TerminateAsync(
        Guid sessionId, Guid userId, string reason, CancellationToken cancellationToken) =>
        (await EndAsync<Guid>(
            userId,
            EndOneSql,
            new { SessionId = sessionId, UserId = userId, Reason = EndReason(reason) },
            cancellationToken)).Count > 0;

    /// <inheritdoc />
    public Task<IReadOnlyList<UserSession>> TerminateWithBrowsersAsync(
        Guid userId, SessionEnding ending, CancellationToken cancellationToken) =>
        NamedLock.RunForOwnerAsync(
            _connectionFactory,
            userId,
            (connection, transaction) => EndWithBrowsersAsync(connection, transaction, userId, ending, cancellationToken),
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<UserSession>> TerminateBrowserAsync(
        Guid userId, string deviceHash, Guid? currentSessionId, string reason, CancellationToken cancellationToken) =>
        NamedLock.RunForOwnerAsync<IReadOnlyList<UserSession>>(
            _connectionFactory,
            userId,
            async (connection, transaction) =>
            {
                var ended = (await connection.QueryAsync<UserSession>(new CommandDefinition(
                    EndBrowserSql,
                    new { UserId = userId, DeviceHash = deviceHash, Reason = EndReason(reason) },
                    transaction,
                    cancellationToken: cancellationToken))).ToList().AsReadOnly();

                await IdpSessionRepository.EndOfBrowserAsync(
                    connection, transaction, userId, deviceHash, currentSessionId, cancellationToken);

                return ended;
            },
            cancellationToken);

    /// <summary>
    /// One ending of a person's sessions: the person's lock, then <paramref name="sql"/>, then the commit.
    /// The lock comes first because an ending takes each row and its index entries, and two endings of one
    /// person can take them in opposite orders; a refresh takes one row by its id, and needs no lock.
    /// </summary>
    /// <returns>What the statement's OUTPUT named: the sessions this call ended, and no others.</returns>
    private Task<IReadOnlyList<T>> EndAsync<T>(
        Guid userId, string sql, object parameters, CancellationToken cancellationToken) =>
        NamedLock.RunForOwnerAsync<IReadOnlyList<T>>(
            _connectionFactory,
            userId,
            async (connection, transaction) =>
                (await connection.QueryAsync<T>(new CommandDefinition(
                    sql, parameters, transaction, cancellationToken: cancellationToken))).ToList().AsReadOnly(),
            cancellationToken);

    /// <summary>
    /// The endings above inside a transaction that already holds the owner's lock and writes more than the
    /// rows: a password with its sessions (<see cref="UserRepository"/>).
    /// </summary>
    /// <param name="ending">Which sessions end; null ends none.</param>
    /// <returns>The sessions this call ended.</returns>
    internal static async Task<IReadOnlyList<UserSession>> EndAsync(
        IDbConnection connection,
        IDbTransaction transaction,
        Guid userId,
        SessionEnding? ending,
        CancellationToken cancellationToken)
    {
        if (ending is null)
        {
            return [];
        }

        return (await connection.QueryAsync<UserSession>(new CommandDefinition(
            ending.ExceptSessionId is null ? EndAllSql : EndOthersSql,
            new { UserId = userId, ending.ExceptSessionId, Reason = EndReason(ending.Reason) },
            transaction,
            cancellationToken: cancellationToken))).ToList().AsReadOnly();
    }

    /// <summary>
    /// <see cref="EndAsync(IDbConnection, IDbTransaction, Guid, SessionEnding?, CancellationToken)"/>, and after
    /// the rows the single sign-on of the person's browsers: ended later, a browser could still open a session
    /// in between.
    /// </summary>
    /// <param name="ending">What ends and what stays; null ends neither a session nor a browser.</param>
    /// <returns>The sessions this call ended.</returns>
    internal static async Task<IReadOnlyList<UserSession>> EndWithBrowsersAsync(
        IDbConnection connection,
        IDbTransaction transaction,
        Guid userId,
        SessionEnding? ending,
        CancellationToken cancellationToken)
    {
        var ended = await EndAsync(connection, transaction, userId, ending, cancellationToken);
        if (ending is not null)
        {
            await IdpSessionRepository.EndAsync(
                connection, transaction, userId, ending.ExceptIdpSession, cancellationToken);
        }

        return ended;
    }

    /// <summary>
    /// Ends the sessions no browser's single sign-on ends (<see cref="EndTiedToNoBrowserSql"/>), inside a
    /// transaction that already holds the owner's lock and ends every browser's.
    /// </summary>
    internal static Task EndTiedToNoBrowserAsync(
        IDbConnection connection,
        IDbTransaction transaction,
        Guid userId,
        CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition(
            EndTiedToNoBrowserSql,
            new { UserId = userId, Reason = TokenRevocationReasons.IdpSessionEnded },
            transaction,
            cancellationToken: cancellationToken));

    // An administrator's own words can be longer than the column, and must not cost the ending.
    private static string? EndReason(string reason) => ColumnText.Truncate(reason, EndReasonMaxLength);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> TerminateForApplicationAsync(
        Guid applicationId,
        string reason,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Only the OAuth token endpoint stamps ApplicationId on a session, so
        // platform sessions (null) are left alone by construction. OUTPUT reports
        // only the rows this statement changed, as in TerminateBeyondLimitAsync:
        // the caller blacklists exactly those, once. No owner's lock: these are the
        // sessions of many people.
        var ended = await connection.QueryAsync<Guid>(@"
            UPDATE [dbo].[UserSessions] SET
                [EndedAt] = GETUTCDATE(),
                [EndReason] = @Reason
            OUTPUT inserted.[Id]
            WHERE [ApplicationId] = @ApplicationId
              AND [EndedAt] IS NULL",
            new { ApplicationId = applicationId, Reason = EndReason(reason) });

        return ended.ToList().AsReadOnly();
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> TerminateForUserAndApplicationAsync(
        Guid userId,
        Guid applicationId,
        string reason,
        CancellationToken cancellationToken) =>
        EndAsync<Guid>(
            userId,
            $@"
            UPDATE t SET
                [EndedAt] = GETUTCDATE(),
                [EndReason] = @Reason
            OUTPUT inserted.[Id]
            FROM [dbo].[UserSessions] t {ByOwner}
            WHERE t.[UserId] = @UserId
              AND t.[ApplicationId] = @ApplicationId
              AND t.[EndedAt] IS NULL",
            new { UserId = userId, ApplicationId = applicationId, Reason = EndReason(reason) },
            cancellationToken);

    /// <inheritdoc />
    public async Task<int> MarkExpiredSessionsEndedAsync(
        int batchSize, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // EndedAt is stamped with ExpiresAt, NOT with the current time: the
        // session ended when it expired, not when this sweep happened to notice.
        // Writing GETUTCDATE() would date every historical session to the day
        // the job first ran, turning "ended at" into "swept at".
        //
        // This is the one cleanup path in the schema whose index already fits:
        // IX_UserSessions_ExpiresAt is filtered on EndedAt IS NULL, which is
        // exactly this predicate. Nothing new had to be added for it.
        //
        // The sweep yields to people (OI-114): when it and someone's act each hold
        // what the other waits for, the database fails the sweep, which runs again
        // at its next round.
        return await connection.ExecuteAsync(MarkExpiredSql, new { BatchSize = batchSize });
    }

    internal const string MarkExpiredSql = @"
            SET DEADLOCK_PRIORITY LOW;
            UPDATE TOP (@BatchSize) [dbo].[UserSessions] SET
                [EndedAt] = [ExpiresAt],
                [EndReason] = 'timeout'
            WHERE [EndedAt] IS NULL
              AND [ExpiresAt] < GETUTCDATE()";

    private sealed record SessionProofRow
    {
        public DateTime LastProofAt { get; init; }
        public int? LastProofMethods { get; init; }
    }
}
