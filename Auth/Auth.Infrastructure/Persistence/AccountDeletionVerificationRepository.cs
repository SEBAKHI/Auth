using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Dapper;
using ErrorOr;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the deletion re-authentication OTP repository.
/// Mirrors the EmailVerificationTokens data access it is modeled on. The live code of an account is read by the
/// account's index (<see cref="SingleUseCodeStatements.WrongInADay"/>).
/// </summary>
public class AccountDeletionVerificationRepository : IAccountDeletionVerificationRepository
{
    private readonly IDbConnectionFactory _connectionFactory;

    public AccountDeletionVerificationRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public Task<bool> TryCreateAsync(AccountDeletionVerification verification, CancellationToken cancellationToken) =>
        NamedLock.RunForOwnerAsync(_connectionFactory, verification.UserId, async (connection, transaction) =>
            await connection.ExecuteAsync(new CommandDefinition(@"
                INSERT INTO [dbo].[AccountDeletionVerifications] (
                    [Id], [UserId], [Email], [OtpHash], [ExpiresAt], [UsedAt], [AttemptCount], [CreatedAt]
                )
                SELECT @Id, @UserId, @Email, @OtpHash, @ExpiresAt, @UsedAt, @AttemptCount, @CreatedAt
                WHERE NOT EXISTS (
                    SELECT 1 FROM [dbo].[AccountDeletionVerifications] WITH (FORCESEEK ([IX_AccountDeletionVerifications_UserId] ([UserId])))
                    WHERE [UserId] = @UserId
                      AND [UsedAt] IS NULL
                      AND [ExpiresAt] > SYSUTCDATETIME()
                      AND [AttemptCount] < @MaxAttempts)",
                new
                {
                    verification.Id,
                    verification.UserId,
                    Email = verification.Email.Value,
                    verification.OtpHash,
                    verification.ExpiresAt,
                    verification.UsedAt,
                    verification.AttemptCount,
                    verification.CreatedAt,
                    AccountDeletionVerification.MaxAttempts
                },
                transaction,
                cancellationToken: cancellationToken)) == 1,
            cancellationToken);

    /// <inheritdoc />
    public async Task<AccountDeletionVerification?> GetLiveAsync(Guid userId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QuerySingleOrDefaultAsync<VerificationDto>(@"
            SELECT TOP (1) [Id], [UserId], [Email], [OtpHash], [ExpiresAt], [UsedAt], [AttemptCount], [CreatedAt]
            FROM [dbo].[AccountDeletionVerifications] WITH (FORCESEEK ([IX_AccountDeletionVerifications_UserId] ([UserId])))
            WHERE [UserId] = @UserId AND [UsedAt] IS NULL AND [ExpiresAt] > SYSUTCDATETIME() AND [AttemptCount] < @MaxAttempts
            ORDER BY [CreatedAt] DESC",
            new { UserId = userId, AccountDeletionVerification.MaxAttempts });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public Task<ErrorOr<int>> TryReserveAttemptAsync(
        AccountDeletionVerification verification, int maxWrongPerDay, CancellationToken cancellationToken) =>
        SingleUseCodeStatements.AccountDeletionVerifications.TryReserveWithinDayAsync(
            _connectionFactory, verification.Id, verification.UserId,
            AccountDeletionVerification.MaxAttempts, maxWrongPerDay, cancellationToken);

    /// <inheritdoc />
    public Task<bool> TryConsumeAsync(Guid verificationId, CancellationToken cancellationToken) =>
        SingleUseCodeStatements.AccountDeletionVerifications.TryConsumeAsync(
            _connectionFactory, verificationId, cancellationToken);

    /// <inheritdoc />
    public Task InvalidateAllForUserAsync(Guid userId, CancellationToken cancellationToken) =>
        NamedLock.RunForOwnerAsync(_connectionFactory, userId, async (connection, transaction) =>
            await connection.ExecuteAsync(new CommandDefinition(@"
                UPDATE t SET
                    [UsedAt] = SYSUTCDATETIME()
                FROM [dbo].[AccountDeletionVerifications] t WITH (FORCESEEK ([IX_AccountDeletionVerifications_UserId] ([UserId])))
                WHERE t.[UserId] = @UserId
                  AND t.[UsedAt] IS NULL",
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)),
            cancellationToken);

    /// <inheritdoc />
    public async Task<int> GetRecentCountAsync(Guid userId, TimeSpan window, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1) FROM [dbo].[AccountDeletionVerifications] WITH (FORCESEEK ([IX_AccountDeletionVerifications_UserId] ([UserId])))
            WHERE [UserId] = @UserId AND [CreatedAt] > @Since",
            new { UserId = userId, Since = DateTime.UtcNow - window });
    }

    /// <inheritdoc />
    public async Task<int> DeleteExpiredAsync(CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.ExecuteAsync(
            "DELETE FROM [dbo].[AccountDeletionVerifications] WHERE [ExpiresAt] < DATEADD(HOUR, -24, SYSUTCDATETIME())");
    }

    // Internal DTO for mapping from database (Email is a value object on the entity)
    private record VerificationDto
    {
        public Guid Id { get; init; }
        public Guid UserId { get; init; }
        public string Email { get; init; } = string.Empty;
        public string OtpHash { get; init; } = string.Empty;
        public DateTime ExpiresAt { get; init; }
        public DateTime? UsedAt { get; init; }
        public int AttemptCount { get; init; }
        public DateTime CreatedAt { get; init; }

        public AccountDeletionVerification ToEntity() => new(
            Id, UserId, Email, OtpHash, ExpiresAt, UsedAt, AttemptCount, CreatedAt);
    }
}
