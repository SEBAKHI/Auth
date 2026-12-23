using System.Data;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Dapper;
using ErrorOr;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the two-factor challenge repository.
/// </summary>
/// <remarks>
/// Every statement here names the purpose it serves (S24): one table holds the
/// challenges of a sign-in, an emailed-code enrollment, a recovery and switching the
/// emailed code off, and a row of one purpose must never answer another. The sweep
/// alone covers every purpose, by expiry.
/// </remarks>
public class TwoFactorChallengeRepository : ITwoFactorChallengeRepository
{
    private const string Columns = @"
                [Id], [UserId], [TokenHash], [IpAddress], [ExpiresAt], [UsedAt], [AttemptCount], [CreatedAt], [PrimaryMethod],
                [Purpose], [EmailCodeHash], [EmailCodeSentAt], [EmailCodeSendCount]";

    // Sending one emailed code (S24, EO6), in ONE statement whose conditions are every
    // limit on sending. The challenge: live, of the purpose, under its three sends, with
    // an attempt left (an exhausted one can never be answered, so it gets no code). The
    // factor: the account's emailed code bound and not locked — for a while or at the
    // consecutive-failure limit — unless this send binds it. The account: its codes of
    // every purpose, under the per-window and the daily cap. The statement runs under the
    // account's lock (NamedLock), so of a burst of requests for one account exactly as many
    // as the caps allow get through, however many arrive at once; the account is named in it
    // too, so the lock is always the one of the rows it sums. FORCESEEK reads those rows by
    // the account's index: a small table is otherwise read whole, and a send waits for the
    // rows of other accounts. A sum counts each challenge's sends by its LAST send, so a
    // challenge whose earlier sends left the window still counts them all: the caps err
    // towards refusing.
    // The new hash is appended (CONCAT reads NULL + ';' as nothing), so the earlier
    // ones stay recognisable as superseded, and the challenge expires the lifetime
    // after this send: a resend never lowers any count. One clock, the database's.
    internal const string ReserveEmailCodeSendSql = @"
            DECLARE @Now DATETIME2 = SYSUTCDATETIME();

            UPDATE c SET
                [EmailCodeSendCount] = c.[EmailCodeSendCount] + 1,
                [EmailCodeSentAt] = @Now,
                [ExpiresAt] = DATEADD(MINUTE, @LifetimeMinutes, @Now),
                [EmailCodeHash] = CONCAT(c.[EmailCodeHash] + N';', @CodeHash)
            OUTPUT inserted.[EmailCodeSendCount] AS [SendCount], inserted.[ExpiresAt]
            FROM [dbo].[TwoFactorChallenges] c
            WHERE c.[Id] = @ChallengeId
              AND c.[UserId] = @UserId
              AND c.[Purpose] = @Purpose
              AND c.[UsedAt] IS NULL
              AND c.[ExpiresAt] > @Now
              AND c.[EmailCodeSendCount] < @PerChallengeMax
              AND c.[AttemptCount] < @MaxAttempts
              AND (@RequireBoundFactor = 0 OR EXISTS (
                    SELECT 1 FROM [dbo].[TwoFactorAuth] f
                    WHERE f.[UserId] = c.[UserId]
                      AND f.[EmailCodeEnabledAt] IS NOT NULL
                      AND ISNULL(f.[EmailLockedUntil], @Now) <= @Now
                      AND (@Hard IS NULL OR f.[EmailFailedAttempts] < @Hard)))
              AND (SELECT ISNULL(SUM(w.[EmailCodeSendCount]), 0)
                   FROM [dbo].[TwoFactorChallenges] w WITH (FORCESEEK)
                   WHERE w.[UserId] = c.[UserId]
                     AND w.[EmailCodeSentAt] > DATEADD(SECOND, -@WindowSeconds, @Now)) < @WindowMax
              AND (SELECT ISNULL(SUM(d.[EmailCodeSendCount]), 0)
                   FROM [dbo].[TwoFactorChallenges] d WITH (FORCESEEK)
                   WHERE d.[UserId] = c.[UserId]
                     AND d.[EmailCodeSentAt] > DATEADD(HOUR, -24, @Now)) < @DailyMax";

    // Every open challenge of the account ends, whatever its purpose (S24, OI-220 (3)):
    // a completed password reset and an administrator's two-factor reset end what the
    // challenges were opened against, so an enrollment or a switch-off begun before
    // them cannot be finished after. A new sign-in ends sign-ins alone. Each of the two
    // resets runs it inside its own transaction. This and the two other
    // updates by account run under the account's lock, as the send does: each changes rows the
    // send sums. FORCESEEK, as there.
    internal const string InvalidateEveryPurposeSql = @"
            UPDATE t SET
                [UsedAt] = SYSUTCDATETIME()
            FROM [dbo].[TwoFactorChallenges] t WITH (FORCESEEK)
            WHERE t.[UserId] = @UserId
              AND t.[UsedAt] IS NULL";

    // The account's send budget back (S24, OI-220 (5)): the per-window and daily sums
    // count a challenge's codes by EmailCodeSentAt, so clearing it on the account's
    // ENDED challenges takes them out of both sums and changes nothing else — a live
    // challenge keeps its time and its own three-send cap. Only a completed password
    // reset runs it.
    internal const string RestoreEmailCodeSendBudgetSql = @"
            UPDATE t SET
                [EmailCodeSentAt] = NULL
            FROM [dbo].[TwoFactorChallenges] t WITH (FORCESEEK)
            WHERE t.[UserId] = @UserId
              AND t.[UsedAt] IS NOT NULL
              AND t.[EmailCodeSentAt] IS NOT NULL";

    private readonly IDbConnectionFactory _connectionFactory;

    public TwoFactorChallengeRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<TwoFactorChallenge?> GetByTokenHashAsync(CredentialHashCandidates candidates, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<TwoFactorChallengeDto>(@"
            SELECT" + Columns + @"
            FROM [dbo].[TwoFactorChallenges]
            WHERE [TokenHash] IN @Hashes
              AND [Purpose] = @Purpose",
            new
            {
                Hashes = candidates.ValuesFor(CredentialPurpose.TwoFactorChallenge),
                Purpose = TwoFactorChallengePurpose.SignIn
            });

        return dto?.ToEntity();
    }

    // The account's live challenge of one purpose. Opening it (OpenLiveIfNoneSql) and reading it
    // back use the same index, each naming it, for the reason given there.
    internal const string LiveForUserSql = @"
            SELECT TOP (1)" + Columns + @"
            FROM [dbo].[TwoFactorChallenges] WITH (FORCESEEK ([IX_TwoFactorChallenges_UserId] ([UserId])))
            WHERE [UserId] = @UserId
              AND [Purpose] = @Purpose
              AND [UsedAt] IS NULL
              AND [ExpiresAt] > SYSUTCDATETIME()
              AND [AttemptCount] < @MaxAttempts
            ORDER BY [CreatedAt] DESC";

    /// <inheritdoc />
    public async Task<TwoFactorChallenge?> GetLiveForUserAsync(
        Guid userId,
        TwoFactorChallengePurpose purpose,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<TwoFactorChallengeDto>(new CommandDefinition(
            LiveForUserSql,
            new { UserId = userId, Purpose = purpose, TwoFactorChallenge.MaxAttempts },
            cancellationToken: cancellationToken));

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public async Task CreateAsync(TwoFactorChallenge challenge, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await InsertAsync(connection, transaction: null, challenge, cancellationToken);
    }

    /// <inheritdoc />
    public Task<ErrorOr<Success>> OpenSignInStepAsync(
        TwoFactorChallenge challenge,
        SignInPremise premise,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        ArgumentNullException.ThrowIfNull(premise);

        return NamedLock.DecideForOwnerAsync(
            _connectionFactory,
            challenge.UserId,
            async (connection, transaction) =>
            {
                var verdict = await AccountLook.JudgeAsync(
                    connection, transaction, challenge.UserId, premise, cancellationToken);
                if (verdict.IsError)
                {
                    return verdict;
                }

                await EndOpenSignInStepsAsync(connection, transaction, challenge.UserId, cancellationToken);
                await InsertAsync(connection, transaction, challenge, cancellationToken);

                return verdict;
            },
            cancellationToken);
    }

    private static Task InsertAsync(
        IDbConnection connection, IDbTransaction? transaction, TwoFactorChallenge challenge, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO [dbo].[TwoFactorChallenges] (
                [Id], [UserId], [TokenHash], [IpAddress], [ExpiresAt], [UsedAt], [AttemptCount], [CreatedAt], [PrimaryMethod],
                [Purpose]
            ) VALUES (
                @Id, @UserId, @TokenHash, @IpAddress, @ExpiresAt, @UsedAt, @AttemptCount, @CreatedAt, @PrimaryMethod,
                @Purpose
            )",
            new
            {
                challenge.Id,
                challenge.UserId,
                challenge.TokenHash,
                challenge.IpAddress,
                challenge.ExpiresAt,
                challenge.UsedAt,
                challenge.AttemptCount,
                challenge.CreatedAt,
                PrimaryMethod = challenge.PrimaryMethod.ToStored(),
                challenge.Purpose
            },
            transaction,
            cancellationToken: cancellationToken));

    internal const string EndOpenSignInStepsSql = @"
            UPDATE t SET
                [UsedAt] = GETUTCDATE()
            FROM [dbo].[TwoFactorChallenges] t WITH (FORCESEEK)
            WHERE t.[UserId] = @UserId
              AND t.[UsedAt] IS NULL
              AND t.[Purpose] = @Purpose";

    /// <summary>
    /// Ends the account's open sign-in steps, inside a transaction that holds the owner's lock. A challenge of
    /// any other purpose stays: a new sign-in does not end a recovery or an enrollment.
    /// </summary>
    internal static Task EndOpenSignInStepsAsync(
        IDbConnection connection, IDbTransaction transaction, Guid userId, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition(
            EndOpenSignInStepsSql,
            new { UserId = userId, Purpose = TwoFactorChallengePurpose.SignIn },
            transaction,
            cancellationToken: cancellationToken));

    // Opening the account's challenge of one purpose only while none of that purpose is
    // live (S24, review of #107): ONE statement, run under the account's lock (NamedLock). Of
    // two requests at the same instant the second waits for the first, finds its row, and
    // inserts nothing. FORCESEEK reads the account's rows by its index, as the send does, and
    // names it here: the condition on [ExpiresAt] fits the table's two indexes on that column too,
    // which hold everybody's challenges: by either of them this would wait for other accounts.
    // "Live" is GetLiveForUserAsync's own reading, so the row this opens is the one it returns.
    internal const string OpenLiveIfNoneSql = @"
            INSERT INTO [dbo].[TwoFactorChallenges] (
                [Id], [UserId], [TokenHash], [IpAddress], [ExpiresAt], [UsedAt], [AttemptCount], [CreatedAt], [PrimaryMethod],
                [Purpose]
            )
            SELECT @Id, @UserId, @TokenHash, @IpAddress, @ExpiresAt, @UsedAt, @AttemptCount, @CreatedAt, @PrimaryMethod,
                   @Purpose
            WHERE NOT EXISTS (
                SELECT 1 FROM [dbo].[TwoFactorChallenges] WITH (FORCESEEK ([IX_TwoFactorChallenges_UserId] ([UserId])))
                WHERE [UserId] = @UserId
                  AND [Purpose] = @Purpose
                  AND [UsedAt] IS NULL
                  AND [ExpiresAt] > SYSUTCDATETIME()
                  AND [AttemptCount] < @MaxAttempts)";

    /// <inheritdoc />
    public async Task<TwoFactorChallenge> GetOrOpenLiveAsync(TwoFactorChallenge candidate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        var opened = await ChangeForUserAsync(
            candidate.UserId,
            OpenLiveIfNoneSql,
            new
            {
                candidate.Id,
                candidate.UserId,
                candidate.TokenHash,
                candidate.IpAddress,
                candidate.ExpiresAt,
                candidate.UsedAt,
                candidate.AttemptCount,
                candidate.CreatedAt,
                PrimaryMethod = candidate.PrimaryMethod.ToStored(),
                candidate.Purpose,
                TwoFactorChallenge.MaxAttempts
            },
            cancellationToken);

        // The candidate is written: it is the answer even when something ends it right after.
        // Read back, it would then be missing, and be written a second time below.
        if (opened == 1)
        {
            return candidate;
        }

        // The one live challenge now, which an earlier request opened, or one at the same
        // instant. Null only when that one died in between; the candidate is then opened,
        // and the next request reuses it.
        var live = await GetLiveForUserAsync(candidate.UserId, candidate.Purpose, cancellationToken);
        if (live is not null)
        {
            return live;
        }

        await CreateAsync(candidate, cancellationToken);
        return candidate;
    }

    /// <inheritdoc />
    /// <remarks>
    /// The challenge is consumed by the sign-in commit, inside the transaction
    /// that also settles the factor (<see cref="TwoFactorStateStore"/>), never
    /// on its own.
    /// </remarks>
    public Task<int?> TryReserveAttemptAsync(Guid challengeId, int maxAttempts, CancellationToken cancellationToken) =>
        TryReserveAttemptAsync(challengeId, TwoFactorChallengePurpose.SignIn, maxAttempts, cancellationToken);

    /// <inheritdoc />
    public Task<int?> TryReserveAttemptAsync(
        Guid challengeId,
        TwoFactorChallengePurpose purpose,
        int maxAttempts,
        CancellationToken cancellationToken) =>
        SingleUseCodeStatements.TwoFactorChallenges.TryReserveAsync(
            _connectionFactory, challengeId, maxAttempts, new { Purpose = purpose }, cancellationToken);

    /// <inheritdoc />
    public async Task<EmailCodeSendReceipt?> TryReserveEmailCodeSendAsync(
        EmailCodeSendReservation reservation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reservation);

        return await NamedLock.RunForOwnerAsync(
            _connectionFactory,
            reservation.UserId,
            (connection, transaction) => connection.QuerySingleOrDefaultAsync<EmailCodeSendReceipt>(new CommandDefinition(
                ReserveEmailCodeSendSql,
                new
                {
                    reservation.ChallengeId,
                    reservation.UserId,
                    reservation.Purpose,
                    reservation.CodeHash,
                    reservation.LifetimeMinutes,
                    PerChallengeMax = TwoFactorChallenge.MaxEmailCodeSends,
                    TwoFactorChallenge.MaxAttempts,
                    reservation.RequireBoundFactor,
                    Hard = reservation.HardLimit,
                    reservation.WindowSeconds,
                    reservation.WindowMax,
                    reservation.DailyMax
                },
                transaction,
                cancellationToken: cancellationToken)),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task RestoreEmailCodeSendBudgetAsync(Guid userId, CancellationToken cancellationToken) =>
        ChangeForUserAsync(userId, RestoreEmailCodeSendBudgetSql, new { UserId = userId }, cancellationToken);

    /// <summary>One statement over the account's challenges, under the account's lock.</summary>
    /// <returns>The rows it wrote.</returns>
    private Task<int> ChangeForUserAsync(Guid userId, string sql, object parameters, CancellationToken cancellationToken) =>
        NamedLock.RunForOwnerAsync(
            _connectionFactory,
            userId,
            (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                sql, parameters, transaction, cancellationToken: cancellationToken)),
            cancellationToken);

    // The sweep yields to people (OI-114): when it and someone's act each hold what the other waits for,
    // the database fails the sweep, which runs again at its next round.
    internal const string CleanupExpiredSql = @"
            SET DEADLOCK_PRIORITY LOW;
            DELETE TOP (@BatchSize) FROM [dbo].[TwoFactorChallenges]
            WHERE [ExpiresAt] < @OlderThan";

    /// <inheritdoc />
    public async Task<int> CleanupExpiredAsync(
        DateTime olderThanUtc, int batchSize, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.ExecuteAsync(
            CleanupExpiredSql, new { OlderThan = olderThanUtc, BatchSize = batchSize });
    }

    // Internal DTO for mapping from database
    private record TwoFactorChallengeDto
    {
        public Guid Id { get; init; }
        public Guid UserId { get; init; }
        public string TokenHash { get; init; } = string.Empty;
        public string? IpAddress { get; init; }
        public DateTime ExpiresAt { get; init; }
        public DateTime? UsedAt { get; init; }
        public int AttemptCount { get; init; }
        public DateTime CreatedAt { get; init; }
        public int? PrimaryMethod { get; init; }
        public byte Purpose { get; init; }
        public string? EmailCodeHash { get; init; }
        public DateTime? EmailCodeSentAt { get; init; }
        public int EmailCodeSendCount { get; init; }

        public TwoFactorChallenge ToEntity() => new(
            Id,
            UserId,
            TokenHash,
            IpAddress,
            ExpiresAt,
            UsedAt,
            AttemptCount,
            CreatedAt,
            AuthenticationMethods.FromStored(PrimaryMethod),
            (TwoFactorChallengePurpose)Purpose,
            EmailCodeHash,
            EmailCodeSentAt,
            EmailCodeSendCount);
    }
}
