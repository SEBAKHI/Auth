using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Authentication;
using Dapper;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the login attempt repository.
/// </summary>
public class LoginAttemptRepository : ILoginAttemptRepository
{
    private readonly IDbConnectionFactory _connectionFactory;

    public LoginAttemptRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task CreateAsync(LoginAttempt attempt, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // The address and agent arrive as the client sent them, so both are cut to
        // their columns here (45 and 500): a longer header must not turn a refused
        // password into a 500 with no row, nor a completed sign-in into a failed one.
        await connection.ExecuteAsync(@"
            INSERT INTO [dbo].[LoginAttempts] (
                [Id], [UserId], [Username], [IsSuccessful], [FailureReason],
                [IpAddress], [UserAgent], [AttemptedAt], [ApplicationId], [TwoFactorChallengeId]
            ) VALUES (
                @Id, @UserId, @Username, @IsSuccessful, @FailureReason,
                LEFT(@IpAddress, 45), LEFT(@UserAgent, 500), @AttemptedAt, @ApplicationId, @TwoFactorChallengeId
            )",
            new
            {
                attempt.Id,
                attempt.UserId,
                Username = attempt.Email.Value, // Map Email property to Username column
                IsSuccessful = attempt.IsSuccess,
                attempt.FailureReason,
                attempt.IpAddress,
                attempt.UserAgent,
                attempt.AttemptedAt,
                attempt.ApplicationId,
                attempt.TwoFactorChallengeId
            });
    }

    /// <inheritdoc />
    public async Task<Guid?> ResolveTwoFactorCeremonyAsync(
        Guid challengeId,
        bool succeeded,
        string? failureReason,
        string? ipAddress,
        string? userAgent,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // The trailing predicate is the whole safety story: it matches only a row
        // still in the open state, so a retry, a duplicate verify, or a late
        // session-limit refusal cannot overwrite an outcome already recorded.
        //
        // On a success the address and agent become the settling request's: the
        // row opened at the password step, and the second step is the one that
        // completed the sign-in. A refused ceremony completed nothing, so its row
        // keeps the password step's address and agent: that is where the password
        // was proven, which the failing-address feed and the person's history need,
        // and spending the last code from elsewhere must not move it. A value the
        // settling request does not have keeps the opening one: an absent header is
        // not evidence, and IpAddress is NOT NULL. Both are cut to their columns: a
        // longer header on the second request must not fail a settled sign-in.
        //
        // The settled row's id comes back (S25, AD6): the sign-in it completed is
        // compared with the account's history, and must never find its own row there.
        // No row back means no open ceremony matched, and the caller is told so (null).
        return await connection.ExecuteScalarAsync<Guid?>(@"
            UPDATE [dbo].[LoginAttempts]
            SET [IsSuccessful] = @Succeeded,
                [FailureReason] = @FailureReason,
                [IpAddress] = CASE WHEN @Succeeded = 1
                    THEN COALESCE(LEFT(@IpAddress, 45), [IpAddress]) ELSE [IpAddress] END,
                [UserAgent] = CASE WHEN @Succeeded = 1
                    THEN COALESCE(LEFT(@UserAgent, 500), [UserAgent]) ELSE [UserAgent] END
            OUTPUT inserted.[Id]
            WHERE [TwoFactorChallengeId] = @ChallengeId
              AND [IsSuccessful] = 0
              AND [FailureReason] IS NULL",
            new
            {
                ChallengeId = challengeId,
                Succeeded = succeeded,
                FailureReason = succeeded ? null : failureReason,
                IpAddress = ipAddress,
                UserAgent = userAgent
            });
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SignInHistoryEntry>> GetSignInHistoryAsync(
        Guid userId,
        int count,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // The rejected-code count lives on the challenge, not on the attempt: the
        // ceremony row is written once at the start and the codes arrive after it.
        // LEFT JOIN so an attempt whose challenge has been purged still lists, with
        // a zero count, rather than vanishing from the user's own history.
        var rows = await connection.QueryAsync<SignInHistoryEntry>(@"
            SELECT TOP (@Count)
                la.[Id],
                la.[AttemptedAt],
                la.[IsSuccessful] AS [IsSuccess],
                la.[FailureReason],
                la.[IpAddress],
                la.[UserAgent],
                la.[TwoFactorChallengeId],
                ISNULL(ch.[AttemptCount], 0) AS [SecondFactorAttempts]
            FROM [dbo].[LoginAttempts] la
            LEFT JOIN [dbo].[TwoFactorChallenges] ch ON ch.[Id] = la.[TwoFactorChallengeId]
            WHERE la.[UserId] = @UserId
            ORDER BY la.[AttemptedAt] DESC",
            new { UserId = userId, Count = count });

        return rows.ToList();
    }

    /// <inheritdoc />
    public async Task<int> CountFailedAttemptsForUserFromIpAsync(
        Guid userId,
        string ipAddress,
        TimeSpan window,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var since = DateTime.UtcNow.Subtract(window);

        // Seeks IX_LoginAttempts_UserId (UserId, AttemptedAt DESC); the address
        // is a residual filter over the few rows one account has in one window.
        // Only genuine wrong passwords count. Refusals ("Account locked",
        // "Source locked") and open two-factor ceremonies (no reason yet) are
        // rows too, and counting them would let every refused retry re-arm the
        // window — one request per window could then keep a shared address
        // refused for ever.
        return await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1) FROM [dbo].[LoginAttempts]
            WHERE [UserId] = @UserId
              AND [IpAddress] = @IpAddress
              AND [IsSuccessful] = 0
              AND [FailureReason] = @WrongPassword
              AND [AttemptedAt] >= @Since",
            new
            {
                UserId = userId,
                IpAddress = ipAddress,
                Since = since,
                WrongPassword = Auth.Domain.Constants.LoginFailureReasons.InvalidPassword
            });
    }

    /// <inheritdoc />
    public async Task<bool> HasSucceededFromAsync(
        Guid userId,
        string? ipAddress,
        string? deviceId,
        TimeSpan lookback,
        CancellationToken cancellationToken)
    {
        if (ipAddress is null && deviceId is null)
        {
            return false;
        }

        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var since = DateTime.UtcNow.Subtract(lookback);

        // Two signals, either suffices: a successful sign-in from this address
        // within the lookback (LoginAttempts, seeking IX_LoginAttempts_UserId),
        // or a LIVE session on this device (UserSessions, seeking the filtered
        // IX_UserSessions_UserId, which is exactly the EndedAt IS NULL rows). A
        // signed-out, revoked or expired session confers nothing: session rows
        // are kept for history, and a device the owner forgot or an
        // administrator revoked must not stay familiar for the life of the
        // table. EXISTS stops at the first matching row of either.
        return await connection.ExecuteScalarAsync<bool>(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1 FROM [dbo].[LoginAttempts]
                WHERE [UserId] = @UserId
                  AND [IsSuccessful] = 1
                  AND @IpAddress IS NOT NULL AND [IpAddress] = @IpAddress
                  AND [AttemptedAt] >= @Since)
            OR EXISTS (
                SELECT 1 FROM [dbo].[UserSessions]
                WHERE [UserId] = @UserId
                  AND [EndedAt] IS NULL
                  AND [ExpiresAt] > GETUTCDATE()
                  AND @DeviceId IS NOT NULL AND [DeviceId] = @DeviceId)
            THEN 1 ELSE 0 END AS BIT)",
            new { UserId = userId, IpAddress = ipAddress, DeviceId = deviceId, Since = since });
    }

    /// <inheritdoc />
    public async Task<int> CleanupOldAttemptsAsync(DateTime olderThan, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.ExecuteAsync(
            "DELETE FROM [dbo].[LoginAttempts] WHERE [AttemptedAt] < @OlderThan",
            new { OlderThan = olderThan });
    }
}
