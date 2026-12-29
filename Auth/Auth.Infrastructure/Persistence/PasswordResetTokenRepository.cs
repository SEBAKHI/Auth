using System.Data;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Dapper;
using Auth.Domain.ValueObjects;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the password reset token repository.
/// </summary>
public class PasswordResetTokenRepository : IPasswordResetTokenRepository
{
    private readonly IDbConnectionFactory _connectionFactory;

    public PasswordResetTokenRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<PasswordResetToken?> GetByTokenHashAsync(CredentialHashCandidates candidates, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<PasswordResetTokenDto>(@"
            SELECT
                [Id], [UserId], [TokenHash], [ExpiresAt], [UsedAt], [CreatedAt]
            FROM [dbo].[PasswordResetTokens]
            WHERE [TokenHash] IN @Hashes
              AND [UsedAt] IS NULL
              AND [ExpiresAt] > GETUTCDATE()",
            new { Hashes = candidates.ValuesFor(CredentialPurpose.PasswordReset) });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public Task<bool> TryCreateAsync(PasswordResetToken token, CancellationToken cancellationToken) =>
        NamedLock.RunForOwnerAsync(_connectionFactory, token.UserId, async (connection, transaction) =>
            await connection.ExecuteAsync(new CommandDefinition(@"
                INSERT INTO [dbo].[PasswordResetTokens] (
                    [Id], [UserId], [TokenHash], [ExpiresAt], [UsedAt], [CreatedAt]
                )
                SELECT @Id, @UserId, @TokenHash, @ExpiresAt, @UsedAt, @CreatedAt
                WHERE NOT EXISTS (
                    SELECT 1 FROM [dbo].[PasswordResetTokens] WITH (FORCESEEK ([IX_PasswordResetTokens_UserId] ([UserId])))
                    WHERE [UserId] = @UserId
                      AND [UsedAt] IS NULL
                      AND [ExpiresAt] > SYSUTCDATETIME())",
                new
                {
                    token.Id,
                    token.UserId,
                    token.TokenHash,
                    token.ExpiresAt,
                    token.UsedAt,
                    token.CreatedAt
                },
                transaction,
                cancellationToken: cancellationToken)) == 1,
            cancellationToken);

    internal const string SpendSql = @"
            UPDATE [dbo].[PasswordResetTokens] SET
                [UsedAt] = GETUTCDATE()
            WHERE [Id] = @TokenId
              AND [UsedAt] IS NULL";

    /// <summary>
    /// Spends a token, only while it is still unused, inside the transaction that writes the password it was
    /// sent for (<see cref="UserRepository.ResetPasswordAsync"/>).
    /// </summary>
    /// <returns>True when this call spent the token; false when it was already spent.</returns>
    internal static async Task<bool> SpendAsync(
        IDbConnection connection, IDbTransaction transaction, Guid tokenId, CancellationToken cancellationToken) =>
        await connection.ExecuteAsync(new CommandDefinition(
            SpendSql, new { TokenId = tokenId }, transaction, cancellationToken: cancellationToken)) == 1;

    /// <inheritdoc />
    public Task InvalidateAllForUserAsync(Guid userId, CancellationToken cancellationToken) =>
        NamedLock.RunForOwnerAsync(_connectionFactory, userId, async (connection, transaction) =>
            await connection.ExecuteAsync(new CommandDefinition(@"
                UPDATE t SET
                    [UsedAt] = GETUTCDATE()
                FROM [dbo].[PasswordResetTokens] t WITH (FORCESEEK ([IX_PasswordResetTokens_UserId] ([UserId])))
                WHERE t.[UserId] = @UserId
                  AND t.[UsedAt] IS NULL",
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)),
            cancellationToken);

    /// <inheritdoc />
    public async Task<int> CleanupExpiredAsync(
        DateTime olderThanUtc, int batchSize, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var deleted = await connection.ExecuteAsync(@"
            DELETE TOP (@BatchSize) FROM [dbo].[PasswordResetTokens]
            WHERE [ExpiresAt] < @OlderThan",
            new { OlderThan = olderThanUtc, BatchSize = batchSize });

        return deleted;
    }

    // Internal DTO for mapping from database
    private record PasswordResetTokenDto
    {
        public Guid Id { get; init; }
        public Guid UserId { get; init; }
        public string TokenHash { get; init; } = string.Empty;
        public DateTime ExpiresAt { get; init; }
        public DateTime? UsedAt { get; init; }
        public DateTime CreatedAt { get; init; }

        public PasswordResetToken ToEntity() => new(
            Id,
            UserId,
            TokenHash,
            ExpiresAt,
            UsedAt,
            CreatedAt);
    }
}
