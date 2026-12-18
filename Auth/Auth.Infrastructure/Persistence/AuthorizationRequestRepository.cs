using System.Data.Common;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Dapper;
using Microsoft.Extensions.Logging;
using Auth.Domain.ValueObjects;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the pending authorize request repository (OI-145).
/// </summary>
/// <remarks>
/// The statements are constants so a test can run each one, as written, against
/// a throwaway database.
/// </remarks>
public class AuthorizationRequestRepository : IAuthorizationRequestRepository
{
    // What R1 counts in a source's partition (OI-326 PR E), in every count of one: a request not completed and
    // still live at @Now. A completion also clears the source's keys (CompleteSql); this does not rely on it.
    internal const string LivePending = "[CompletedByUserId] IS NULL AND [ExpiresAt] > @Now";

    // R1: one statement counts the live pending requests of the source's partition, and of its /48 when it
    // has one, and inserts only under both ceilings. A completed request counts on its person instead. No lock
    // is taken: two requests counting at the same moment may both pass a partition with one place left, a few
    // rows over, which the gateway's general bucket bounds.
    internal const string InsertSql = @"
            INSERT INTO [dbo].[AuthorizationRequests] (
                [Id], [HandleHash], [ApplicationId], [ClientId], [ResponseType],
                [RedirectUri], [CodeChallenge], [CodeChallengeMethod], [State], [Prompt],
                [MaxAge], [Scope], [CreateOrganization], [CreatedAt], [ExpiresAt],
                [UiLocale], [UiTheme], [Resource], [SourceKey], [SourceWideKey]
            )
            SELECT
                @Id, @HandleHash, @ApplicationId, @ClientId, @ResponseType,
                @RedirectUri, @CodeChallenge, @CodeChallengeMethod, @State, @Prompt,
                @MaxAge, @Scope, @CreateOrganization, @CreatedAt, @ExpiresAt,
                @UiLocale, @UiTheme, @Resource, @SourceKey, @SourceWideKey
            WHERE (SELECT COUNT(1) FROM [dbo].[AuthorizationRequests]
                   WHERE [SourceKey] = @SourceKey AND " + LivePending + @") < @Ceiling
              AND (@SourceWideKey IS NULL
                   OR (SELECT COUNT(1) FROM [dbo].[AuthorizationRequests]
                       WHERE [SourceWideKey] = @SourceWideKey AND " + LivePending + @") < @WideCeiling)";

    // After a refusal only: when each full layer frees a place. A layer holding C or more counts as full; it
    // frees a place when it holds fewer than C, so the wait is the expiry of its C-th newest live pending
    // request: its oldest when it holds exactly C, a later one when a saved lower number or two requests at
    // once left it holding more. Read apart from the insert, so a place may have freed meanwhile: then no row.
    // TOP over the key and expiry index reads at most C rows of each layer.
    internal const string FullLayersSql = @"
            SELECT CAST(0 AS BIT) AS [WideLayer], MIN([ExpiresAt]) AS [OldestExpiresAt]
            FROM (SELECT TOP (@Ceiling) [ExpiresAt] FROM [dbo].[AuthorizationRequests]
                  WHERE [SourceKey] = @SourceKey AND " + LivePending + @"
                  ORDER BY [ExpiresAt] DESC) AS [Newest]
            HAVING COUNT(1) >= @Ceiling
            UNION ALL
            SELECT CAST(1 AS BIT), MIN([ExpiresAt])
            FROM (SELECT TOP (@WideCeiling) [ExpiresAt] FROM [dbo].[AuthorizationRequests]
                  WHERE [SourceWideKey] = @SourceWideKey AND " + LivePending + @"
                  ORDER BY [ExpiresAt] DESC) AS [WideNewest]
            HAVING COUNT(1) >= @WideCeiling";

    // R1's completion: the request counts on the person whose sign-in completed it while that person holds
    // fewer than the ceiling of live completed requests, and leaves its source's keys in the same statement,
    // so no pending count reads it again and a row tied to a person no longer carries their network (an IPv4
    // key is the address). Else it stays on its source, keys and all. Once completed, it keeps its first person.
    internal const string CompleteSql = @"
            UPDATE [dbo].[AuthorizationRequests] SET
                [CompletedByUserId] = @UserId,
                [SourceKey] = NULL,
                [SourceWideKey] = NULL
            WHERE [Id] = @Id
              AND [CompletedByUserId] IS NULL
              AND (SELECT COUNT(1) FROM [dbo].[AuthorizationRequests]
                   WHERE [CompletedByUserId] = @UserId AND [ExpiresAt] > @Now) < @Ceiling";

    /// <summary>
    /// Expired rows removed with every insert, so cleanup outpaces creation and
    /// the table stays near the requests that can still resume.
    /// </summary>
    internal const int PurgeOnInsert = 2;

    // Runs before every insert. Every sessionless authorize writes a row, which R1
    // bounds per network and per /48 but not in total, and the daily sweep stops at
    // its per-run ceiling (200,000 rows by default), which some 170 networks at R1's
    // ceiling already exceed: without this the table would outgrow the sweep under a
    // spread-out flood. READPAST skips rows another insert is purging, so two
    // sign-ins never wait on each other.
    internal const string PurgeExpiredSql = @"
            DELETE TOP (@PurgeBatch) FROM [dbo].[AuthorizationRequests] WITH (READPAST)
            WHERE [ExpiresAt] < @Now";

    internal const string GetLiveByHandleHashSql = @"
            SELECT
                [Id], [HandleHash], [ApplicationId], [ClientId], [ResponseType],
                [RedirectUri], [CodeChallenge], [CodeChallengeMethod], [State], [Prompt],
                [MaxAge], [Scope], [CreateOrganization], [CreatedAt], [ExpiresAt],
                [UiLocale], [UiTheme], [Resource]
            FROM [dbo].[AuthorizationRequests]
            WHERE [HandleHash] IN @Hashes
              AND [ExpiresAt] > @Now";

    internal const string ClearCreateOrganizationSql = @"
            UPDATE [dbo].[AuthorizationRequests] SET
                [CreateOrganization] = 0
            WHERE [Id] = @Id";

    internal const string CleanupExpiredSql = @"
            DELETE TOP (@BatchSize) FROM [dbo].[AuthorizationRequests]
            WHERE [ExpiresAt] < @OlderThan";

    private readonly IDbConnectionFactory _connectionFactory;
    private readonly ILogger<AuthorizationRequestRepository> _logger;

    public AuthorizationRequestRepository(
        IDbConnectionFactory connectionFactory,
        ILogger<AuthorizationRequestRepository> logger)
    {
        _connectionFactory = connectionFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<PendingRequestRefusal?> TryCreateAsync(
        AuthorizationRequest request, PendingRequestCeiling ceiling, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Housekeeping, best effort: a purge that times out or is chosen as a
        // deadlock victim (it shares the index with the daily sweep) must not fail
        // the sign-in it rides on. Only the database's own failure is caught, never
        // cancellation, and the insert below still fails loudly on its own.
        try
        {
            // Judged on the application's clock, as the resume and the sweep are.
            await connection.ExecuteAsync(
                PurgeExpiredSql, new { PurgeBatch = PurgeOnInsert, Now = request.CreatedAt });
        }
        catch (DbException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "Purging expired pending authorize requests failed; the new request is stored anyway and the daily sweep removes them");
        }

        var stored = await connection.ExecuteAsync(InsertSql, new
        {
            request.Id,
            request.HandleHash,
            request.ApplicationId,
            request.ClientId,
            request.ResponseType,
            request.RedirectUri,
            request.CodeChallenge,
            request.CodeChallengeMethod,
            request.State,
            request.Prompt,
            request.MaxAge,
            request.Scope,
            request.CreateOrganization,
            request.CreatedAt,
            request.ExpiresAt,
            UiLocale = request.Hints.Language,
            UiTheme = request.Hints.Theme,
            request.Resource,
            ceiling.SourceKey,
            ceiling.SourceWideKey,
            ceiling.Ceiling,
            ceiling.WideCeiling,
            Now = request.CreatedAt
        });
        if (stored > 0)
        {
            return null;
        }

        // The network's own layer refuses first, as the limiters' layers do; the /48 only when the network
        // had room. Both full: a place is free in both once the later of the two layers' waits has passed.
        var full = (await connection.QueryAsync<FullLayer>(FullLayersSql, new
        {
            ceiling.SourceKey,
            ceiling.SourceWideKey,
            ceiling.Ceiling,
            ceiling.WideCeiling,
            Now = request.CreatedAt
        })).ToList();

        return new PendingRequestRefusal(
            full.Count == 0
                ? request.CreatedAt
                : DateTime.SpecifyKind(full.Max(layer => layer.OldestExpiresAt), DateTimeKind.Utc),
            OnWideLayer: full.Count > 0 && full.All(layer => layer.WideLayer));
    }

    /// <inheritdoc />
    public async Task CompleteAsync(Guid id, Guid userId, int ceiling, DateTime nowUtc, CancellationToken cancellationToken)
    {
        // The code is already issued: a failure here leaves the request on its source, never the sign-in
        // failed. Opening the connection is inside, as a pool that has no connection to give throws
        // InvalidOperationException; only the database's own failures are caught, never cancellation.
        try
        {
            using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);
            await connection.ExecuteAsync(CompleteSql, new { Id = id, UserId = userId, Ceiling = ceiling, Now = nowUtc });
        }
        catch (Exception ex) when ((ex is DbException or InvalidOperationException) && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "Counting pending authorize request {AuthorizationRequestId} on the person who completed it failed; it keeps counting on its source",
                id);
        }
    }

    /// <inheritdoc />
    public async Task<AuthorizationRequest?> GetLiveByHandleHashAsync(
        CredentialHashCandidates candidates, DateTime nowUtc, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<AuthorizationRequestDto>(
            GetLiveByHandleHashSql, new { Hashes = candidates.ValuesFor(CredentialPurpose.AuthorizationRequestHandle), Now = nowUtc });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public async Task ClearCreateOrganizationAsync(Guid id, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(ClearCreateOrganizationSql, new { Id = id });
    }

    /// <inheritdoc />
    public async Task<int> CleanupExpiredAsync(
        DateTime olderThanUtc, int batchSize, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.ExecuteAsync(
            CleanupExpiredSql, new { OlderThan = olderThanUtc, BatchSize = batchSize });
    }

    /// <summary>One full layer of <see cref="FullLayersSql"/>: which, and when it frees a place.</summary>
    private sealed record FullLayer
    {
        public bool WideLayer { get; init; }
        public DateTime OldestExpiresAt { get; init; }
    }

    // Internal DTO for mapping from database
    private record AuthorizationRequestDto
    {
        public Guid Id { get; init; }
        public string HandleHash { get; init; } = string.Empty;
        public Guid ApplicationId { get; init; }
        public string ClientId { get; init; } = string.Empty;
        public string ResponseType { get; init; } = string.Empty;
        public string RedirectUri { get; init; } = string.Empty;
        public string CodeChallenge { get; init; } = string.Empty;
        public string CodeChallengeMethod { get; init; } = string.Empty;
        public string? State { get; init; }
        public string? Prompt { get; init; }
        public int? MaxAge { get; init; }
        public string Scope { get; init; } = string.Empty;
        public bool CreateOrganization { get; init; }
        public DateTime CreatedAt { get; init; }
        public DateTime ExpiresAt { get; init; }
        public string? UiLocale { get; init; }
        public string? UiTheme { get; init; }
        public string? Resource { get; init; }

        public AuthorizationRequest ToEntity() => new(
            Id,
            HandleHash,
            ApplicationId,
            ClientId,
            ResponseType,
            RedirectUri,
            CodeChallenge,
            CodeChallengeMethod,
            State,
            Prompt,
            MaxAge,
            Scope,
            CreateOrganization,
            CreatedAt,
            ExpiresAt,
            // Read back through the same resolution as authorize: a stored value is
            // already resolved and reads as itself. A language this build no longer
            // supports reads as English, as authorize would show it; an unknown
            // colour mode reads as none. NULL reads as no hint.
            PresentationHints.From(UiLocale, UiTheme),
            Resource);
    }
}
