using Auth.Application.Security.Keyring;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Dapper;
using Auth.Domain.ValueObjects;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the webhook key repository.
/// </summary>
public class WebhookKeyRepository : IWebhookKeyRepository
{
    // The column width of [RevokeReason] in WebhookKeys.sql: a reason is cut to fit, never refused, so that
    // the revocation it explains always happens.
    private const int RevokeReasonMaxLength = 200;

    private readonly IDbConnectionFactory _connectionFactory;

    public WebhookKeyRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<WebhookKey?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<WebhookKeyDto>(
            "SELECT * FROM [dbo].[WebhookKeys] WHERE [Id] = @Id",
            new { Id = id });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public async Task<WebhookKey?> GetByHashAsync(CredentialHashCandidates candidates, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // A key only validates while its owning application is alive: joining
        // Applications closes the hole where keys of inactive or soft-deleted
        // applications kept authenticating.
        var dto = await connection.QueryFirstOrDefaultAsync<WebhookKeyDto>(@"
            SELECT k.* FROM [dbo].[WebhookKeys] k
            INNER JOIN [dbo].[Applications] a ON a.[Id] = k.[ApplicationId]
            WHERE k.[KeyHash] IN @Hashes
              AND k.[RevokedAt] IS NULL
              AND (k.[ExpiresAt] IS NULL OR k.[ExpiresAt] > GETUTCDATE())
              AND a.[IsActive] = 1 AND a.[IsDeleted] = 0",
            new { Hashes = candidates.ValuesFor(CredentialPurpose.WebhookKey) });

        return dto?.ToEntity();
    }

    private static readonly IReadOnlyDictionary<string, string[]> SortColumns = SortSql.Map(
        (SortFields.WebhookKeys.Name, ["[Name]"]),
        (SortFields.WebhookKeys.Description, ["[Description]"]),
        (SortFields.WebhookKeys.KeyPrefix, ["[KeyPrefix]"]),
        (SortFields.WebhookKeys.TargetUrl, ["[TargetUrl]"]),
        (SortFields.WebhookKeys.Environment, ["[Environment]"]),
        (SortFields.WebhookKeys.CreatedAt, ["[CreatedAt]"]),
        (SortFields.WebhookKeys.ExpiresAt, ["[ExpiresAt]"]),
        (SortFields.WebhookKeys.LastUsedAt, ["[LastUsedAt]"]),
        (SortFields.WebhookKeys.RevokedAt, ["[RevokedAt]"]));

    /// <inheritdoc />
    public async Task<IReadOnlyList<WebhookKey>> ListAsync(
        Guid? applicationId,
        string? sortBy,
        SortDirection sortDirection,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var orderBy = SortSql.OrderBy(SortColumns, sortBy, sortDirection, "[CreatedAt] DESC", "[Id]");

        // Branched rather than a single "@ApplicationId IS NULL OR ...": that predicate is
        // not sargable and would cost the single-application path its
        // IX_WebhookKeys_ApplicationId seek. Both fragments are constants.
        var where = applicationId.HasValue ? "WHERE [ApplicationId] = @ApplicationId" : string.Empty;

        var dtos = await connection.QueryAsync<WebhookKeyDto>($@"
            SELECT * FROM [dbo].[WebhookKeys]
            {where}
            ORDER BY {orderBy}",
            new { ApplicationId = applicationId });

        return dtos.Select(dto => dto.ToEntity()).ToList();
    }

    /// <inheritdoc />
    public async Task<WebhookKey> CreateAsync(WebhookKey webhookKey, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(@"
            INSERT INTO [dbo].[WebhookKeys] (
                [Id], [ApplicationId], [Name], [Description], [KeyPrefix], [KeyHash],
                [TargetUrl], [Environment], [CreatedAt], [CreatedBy], [ExpiresAt]
            ) VALUES (
                @Id, @ApplicationId, @Name, @Description, @KeyPrefix, @KeyHash,
                @TargetUrl, @Environment, @CreatedAt, @CreatedBy, @ExpiresAt
            )",
            new
            {
                webhookKey.Id,
                webhookKey.ApplicationId,
                webhookKey.Name,
                webhookKey.Description,
                webhookKey.KeyPrefix,
                webhookKey.KeyHash,
                webhookKey.TargetUrl,
                webhookKey.Environment,
                webhookKey.CreatedAt,
                webhookKey.CreatedBy,
                webhookKey.ExpiresAt
            });

        return webhookKey;
    }

    /// <inheritdoc />
    public async Task UpdateAsync(WebhookKey webhookKey, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(@"
            UPDATE [dbo].[WebhookKeys] SET
                [ExpiresAt] = @ExpiresAt,
                [LastUsedAt] = @LastUsedAt,
                [RevokedAt] = @RevokedAt,
                [RevokedBy] = @RevokedBy,
                [RevokeReason] = @RevokeReason
            WHERE [Id] = @Id",
            new
            {
                webhookKey.Id,
                webhookKey.ExpiresAt,
                webhookKey.LastUsedAt,
                webhookKey.RevokedAt,
                webhookKey.RevokedBy,
                RevokeReason = ColumnText.Truncate(webhookKey.RevokeReason, RevokeReasonMaxLength)
            });
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(
            "DELETE FROM [dbo].[WebhookKeys] WHERE [Id] = @Id",
            new { Id = id });
    }

    /// <inheritdoc />
    public async Task RecordUsageAsync(Guid webhookKeyId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(@"
            UPDATE [dbo].[WebhookKeys] SET [LastUsedAt] = GETUTCDATE()
            WHERE [Id] = @Id",
            new { Id = webhookKeyId });
    }

    /// <inheritdoc />
    public async Task<bool> UpgradeKeyHashAsync(
        Guid webhookKeyId, string matchedHash, string newHash, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Conditional on the fingerprint the validation matched, never a blind write:
        // a concurrent re-hash, a rotation or a revoke that got there first wins, and
        // this one changes nothing.
        var affected = await connection.ExecuteAsync(@"
            UPDATE [dbo].[WebhookKeys] SET [KeyHash] = @NewHash
            WHERE [Id] = @Id AND [KeyHash] = @MatchedHash",
            new { Id = webhookKeyId, MatchedHash = matchedHash, NewHash = newHash });

        return affected > 0;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<int, int>> CountLiveByHmacKeyAsync(CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // The stored fingerprints of the live keys, counted by the key that computed each
        // in C# (WebhookKeyHashFormat.CountByKey), the one reader of the stored shape: the
        // legacy form counts for key 1. Fingerprints are not secrets, and webhook keys are
        // few (a handful per application).
        var hashes = await connection.QueryAsync<string>(@"
            SELECT [KeyHash]
            FROM [dbo].[WebhookKeys]
            WHERE [RevokedAt] IS NULL AND ([ExpiresAt] IS NULL OR [ExpiresAt] > GETUTCDATE())");

        return WebhookKeyHashFormat.CountByKey(hashes);
    }

    /// <inheritdoc />
    public async Task<int> GetHighestHmacKeyIdAsync(CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Every row, revoked and expired ones included: a stored fingerprint names its key for
        // as long as the row exists. Read in C# by WebhookKeyHashFormat, the one reader of the
        // stored shape.
        var hashes = await connection.QueryAsync<string>(new CommandDefinition(@"
            SELECT [KeyHash]
            FROM [dbo].[WebhookKeys]", cancellationToken: cancellationToken));

        return WebhookKeyHashFormat.HighestKeyId(hashes);
    }

    private record WebhookKeyDto
    {
        public Guid Id { get; init; }
        public Guid ApplicationId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string? Description { get; init; }
        public string KeyPrefix { get; init; } = string.Empty;
        public string KeyHash { get; init; } = string.Empty;
        public string TargetUrl { get; init; } = string.Empty;
        public string Environment { get; init; } = "production";
        public DateTime CreatedAt { get; init; }
        public Guid CreatedBy { get; init; }
        public DateTime? ExpiresAt { get; init; }
        public DateTime? LastUsedAt { get; init; }
        public DateTime? RevokedAt { get; init; }
        public Guid? RevokedBy { get; init; }
        public string? RevokeReason { get; init; }

        public WebhookKey ToEntity() => new(
            Id,
            ApplicationId,
            Name,
            Description,
            KeyPrefix,
            KeyHash,
            TargetUrl,
            Environment,
            CreatedAt,
            CreatedBy,
            ExpiresAt,
            LastUsedAt,
            RevokedAt,
            RevokedBy,
            RevokeReason);
    }
}
