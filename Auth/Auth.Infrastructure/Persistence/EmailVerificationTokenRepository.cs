using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Dapper;
using ErrorOr;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the email verification token repository. The live code of an account is read by the
/// account's index (<see cref="SingleUseCodeStatements.WrongInADay"/>).
/// </summary>
public class EmailVerificationTokenRepository : IEmailVerificationTokenRepository
{
    private readonly IDbConnectionFactory _connectionFactory;

    public EmailVerificationTokenRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<EmailVerificationToken?> GetValidTokenForUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<EmailVerificationTokenDto>(@"
            SELECT TOP 1
                [Id], [UserId], [OtpHash], [Email], [ExpiresAt], [UsedAt], [AttemptCount], [CreatedAt]
            FROM [dbo].[EmailVerificationTokens] WITH (FORCESEEK ([IX_EmailVerificationTokens_UserId] ([UserId])))
            WHERE [UserId] = @UserId
              AND [UsedAt] IS NULL
              AND [ExpiresAt] > GETUTCDATE()
            ORDER BY [CreatedAt] DESC",
            new { UserId = userId });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public async Task CreateAsync(EmailVerificationToken token, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(@"
            INSERT INTO [dbo].[EmailVerificationTokens] (
                [Id], [UserId], [OtpHash], [Email], [ExpiresAt], [UsedAt], [AttemptCount], [CreatedAt]
            ) VALUES (
                @Id, @UserId, @OtpHash, @Email, @ExpiresAt, @UsedAt, @AttemptCount, @CreatedAt
            )",
            new
            {
                token.Id,
                token.UserId,
                token.OtpHash,
                Email = token.Email.Value,
                token.ExpiresAt,
                token.UsedAt,
                token.AttemptCount,
                token.CreatedAt
            });
    }

    /// <inheritdoc />
    public Task<bool> TryCreateAsync(EmailVerificationToken token, CancellationToken cancellationToken) =>
        NamedLock.RunForOwnerAsync(_connectionFactory, token.UserId, async (connection, transaction) =>
            await connection.ExecuteAsync(new CommandDefinition(@"
                INSERT INTO [dbo].[EmailVerificationTokens] (
                    [Id], [UserId], [OtpHash], [Email], [ExpiresAt], [UsedAt], [AttemptCount], [CreatedAt]
                )
                SELECT @Id, @UserId, @OtpHash, @Email, @ExpiresAt, @UsedAt, @AttemptCount, @CreatedAt
                WHERE NOT EXISTS (
                    SELECT 1 FROM [dbo].[EmailVerificationTokens] WITH (FORCESEEK ([IX_EmailVerificationTokens_UserId] ([UserId])))
                    WHERE [UserId] = @UserId
                      AND [UsedAt] IS NULL
                      AND [ExpiresAt] > SYSUTCDATETIME()
                      AND [AttemptCount] < @MaxAttempts)",
                new
                {
                    token.Id,
                    token.UserId,
                    token.OtpHash,
                    Email = token.Email.Value,
                    token.ExpiresAt,
                    token.UsedAt,
                    token.AttemptCount,
                    token.CreatedAt,
                    EmailVerificationToken.MaxAttempts
                },
                transaction,
                cancellationToken: cancellationToken)) == 1,
            cancellationToken);

    /// <inheritdoc />
    public Task<ErrorOr<int>> TryReserveAttemptAsync(
        EmailVerificationToken token, int maxWrongPerDay, CancellationToken cancellationToken) =>
        SingleUseCodeStatements.EmailVerificationTokens.TryReserveWithinDayAsync(
            _connectionFactory, token.Id, token.UserId, EmailVerificationToken.MaxAttempts, maxWrongPerDay, cancellationToken);

    /// <inheritdoc />
    public Task<bool> TryConsumeAsync(Guid tokenId, CancellationToken cancellationToken) =>
        SingleUseCodeStatements.EmailVerificationTokens.TryConsumeAsync(
            _connectionFactory, tokenId, cancellationToken);

    /// <inheritdoc />
    public Task InvalidateAllForUserAsync(Guid userId, CancellationToken cancellationToken) =>
        NamedLock.RunForOwnerAsync(_connectionFactory, userId, async (connection, transaction) =>
            await connection.ExecuteAsync(new CommandDefinition(@"
                UPDATE t SET
                    [UsedAt] = GETUTCDATE()
                FROM [dbo].[EmailVerificationTokens] t WITH (FORCESEEK ([IX_EmailVerificationTokens_UserId] ([UserId])))
                WHERE t.[UserId] = @UserId
                  AND t.[UsedAt] IS NULL",
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)),
            cancellationToken);

    /// <inheritdoc />
    public async Task<int> GetRecentTokenCountAsync(string email, TimeSpan window, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var count = await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1) FROM [dbo].[EmailVerificationTokens]
            WHERE [Email] = @Email
              AND [CreatedAt] > DATEADD(SECOND, -@WindowSeconds, GETUTCDATE())",
            new { Email = email.ToLowerInvariant(), WindowSeconds = (int)window.TotalSeconds });

        return count;
    }

    /// <inheritdoc />
    public async Task<int> CleanupExpiredAsync(
        DateTime olderThanUtc, int batchSize, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var deleted = await connection.ExecuteAsync(@"
            DELETE TOP (@BatchSize) FROM [dbo].[EmailVerificationTokens]
            WHERE [ExpiresAt] < @OlderThan",
            new { OlderThan = olderThanUtc, BatchSize = batchSize });

        return deleted;
    }

    // Internal DTO for mapping from database
    private record EmailVerificationTokenDto
    {
        public Guid Id { get; init; }
        public Guid UserId { get; init; }
        public string OtpHash { get; init; } = string.Empty;
        public string Email { get; init; } = string.Empty;
        public DateTime ExpiresAt { get; init; }
        public DateTime? UsedAt { get; init; }
        public int AttemptCount { get; init; }
        public DateTime CreatedAt { get; init; }

        public EmailVerificationToken ToEntity() => new(
            Id,
            UserId,
            OtpHash,
            Email,
            ExpiresAt,
            UsedAt,
            AttemptCount,
            CreatedAt);
    }
}
