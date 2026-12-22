using System.Data;
using Auth.Application.Notifications;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Notifications;
using Dapper;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the notification outbox. Claiming uses a single
/// UPDATE ... OUTPUT with READPAST row locking, so concurrent claimers (or a
/// dispatcher racing a crashed predecessor's reclaim) never double-deliver.
/// </summary>
public class NotificationOutboxRepository : INotificationOutboxRepository
{
    /// <summary>Rows per statement of the retention sweep: below SQL Server's lock-escalation threshold.</summary>
    internal const int SweepBatchSize = 4000;

    /// <summary>
    /// The subject of the message <c>o</c> as the delivery log shows it, searches it, and keeps it once the bodies
    /// are gone. For a type that carries a code or a link, it is the subject only when the template it was made
    /// from names neither: a template that is gone cannot say so.
    /// </summary>
    /// <remarks>
    /// The names are compared letter by letter whatever the case, and not by the rules of the database's language:
    /// in Turkish, for one, <c>i</c> and <c>I</c> are different letters. All that is written into it is a constant.
    /// </remarks>
    private static readonly string ShownSubject = $@"
                CASE WHEN o.[NotificationTypeCode] IN ({string.Join(", ", NotificationTypeCodes.SensitiveContentCodes.Order(StringComparer.Ordinal).Select(code => $"N'{code}'"))})
                      AND NOT EXISTS (
                          SELECT 1 FROM [dbo].[NotificationTemplateTranslations] t
                          WHERE t.[VersionId] = o.[TemplateVersionId] AND t.[LanguageCode] = o.[LanguageCode]
                            AND {string.Join(" AND ", SecretVariables.Links.Concat(SecretVariables.Codes).Select(name => $"UPPER(t.[Subject] COLLATE Latin1_General_100_BIN2) NOT LIKE N'%{name.ToUpperInvariant()}%'"))})
                     THEN N'{NotificationTypeCodes.RedactedBody}'
                     ELSE o.[Subject] END";

    private static readonly IReadOnlyDictionary<string, string[]> SortColumns = SortSql.Map(
        ("typeCode", ["o.[NotificationTypeCode]"]),
        ("recipient", ["o.[Recipient]"]),
        ("languageCode", ["o.[LanguageCode]"]),
        ("status", ["o.[Status]"]),
        ("attemptCount", ["o.[AttemptCount]"]),
        ("nextAttemptAt", ["o.[NextAttemptAt]"]),
        ("sentAt", ["o.[SentAt]"]),
        ("createdAt", ["o.[CreatedAt]"]));

    private readonly IDbConnectionFactory _connectionFactory;

    public NotificationOutboxRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task EnqueueAsync(NotificationOutboxMessage message, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(@"
            INSERT INTO [dbo].[NotificationOutbox]
                ([Id], [NotificationTypeCode], [Channel], [ApplicationId], [Recipient], [RecipientName],
                 [RecipientUserId], [LanguageCode], [TemplateId], [TemplateVersionId], [TemplateVersionNumber], [Subject],
                 [BodyHtml], [BodyText], [Status], [AttemptCount], [NextAttemptAt], [CreatedAt], [CreatedBy])
            VALUES
                (@Id, @NotificationTypeCode, @Channel, @ApplicationId, @Recipient, @RecipientName,
                 @RecipientUserId, @LanguageCode, @TemplateId, @TemplateVersionId, @TemplateVersionNumber, @Subject,
                 @BodyHtml, @BodyText, @Status, @AttemptCount, @NextAttemptAt, @CreatedAt, @CreatedBy)",
            new
            {
                message.Id,
                message.NotificationTypeCode,
                Channel = (byte)message.Channel,
                message.ApplicationId,
                message.Recipient,
                message.RecipientName,
                message.RecipientUserId,
                message.LanguageCode,
                message.TemplateId,
                message.TemplateVersionId,
                message.TemplateVersionNumber,
                message.Subject,
                message.BodyHtml,
                message.BodyText,
                Status = (byte)message.Status,
                message.AttemptCount,
                message.NextAttemptAt,
                message.CreatedAt,
                message.CreatedBy
            });
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<NotificationOutboxMessage>> ClaimBatchAsync(
        int batchSize,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var rows = await connection.QueryAsync<OutboxRow>(@"
            UPDATE TOP (@BatchSize) [dbo].[NotificationOutbox] WITH (ROWLOCK, READPAST)
            SET [Status] = 1, [ClaimedAt] = GETUTCDATE()
            OUTPUT inserted.*
            WHERE [Status] IN (0, 3) AND [NextAttemptAt] <= GETUTCDATE()",
            new { BatchSize = batchSize });

        return rows.Select(row => row.ToEntity()).ToList();
    }

    /// <inheritdoc />
    public async Task MarkSentAsync(Guid id, bool redactBody, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Sensitive bodies (one-time codes / tokenized links) are overwritten
        // the moment delivery succeeds — the delivery log keeps the metadata,
        // never the secret. A subject that can hold one goes with them.
        await connection.ExecuteAsync(redactBody
            ? $@"
            UPDATE o
            SET [Status] = 2, [SentAt] = GETUTCDATE(), [LastError] = NULL,
                [BodyHtml] = @RedactedBody, [BodyText] = @RedactedBody,
                [Subject] = {ShownSubject}
            FROM [dbo].[NotificationOutbox] o
            WHERE o.[Id] = @Id"
            : @"
            UPDATE [dbo].[NotificationOutbox]
            SET [Status] = 2, [SentAt] = GETUTCDATE(), [LastError] = NULL
            WHERE [Id] = @Id",
            new { Id = id, RedactedBody = NotificationTypeCodes.RedactedBody });
    }

    /// <inheritdoc />
    public async Task MarkFailedAsync(
        Guid id,
        string error,
        DateTime nextAttemptAt,
        int maxAttempts,
        bool redactBody,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // One statement decides retry vs dead-letter from the incremented count.
        // A sensitive body goes with the dead-letter, in the same statement: no retry
        // will ever need the code or link it carries (S24, EO3). A retry keeps it.
        // A subject that can hold one goes and stays with the bodies.
        await connection.ExecuteAsync(redactBody
            ? $@"
            UPDATE o
            SET [AttemptCount] = [AttemptCount] + 1,
                [LastError] = @Error,
                [NextAttemptAt] = @NextAttemptAt,
                [Status] = CASE WHEN [AttemptCount] + 1 >= @MaxAttempts THEN 4 ELSE 3 END,
                [BodyHtml] = CASE WHEN [AttemptCount] + 1 >= @MaxAttempts THEN @RedactedBody ELSE [BodyHtml] END,
                [BodyText] = CASE WHEN [AttemptCount] + 1 >= @MaxAttempts THEN @RedactedBody ELSE [BodyText] END,
                [Subject] = CASE WHEN [AttemptCount] + 1 >= @MaxAttempts THEN {ShownSubject} ELSE [Subject] END,
                [ClaimedAt] = NULL
            FROM [dbo].[NotificationOutbox] o
            WHERE o.[Id] = @Id"
            : @"
            UPDATE [dbo].[NotificationOutbox]
            SET [AttemptCount] = [AttemptCount] + 1,
                [LastError] = @Error,
                [NextAttemptAt] = @NextAttemptAt,
                [Status] = CASE WHEN [AttemptCount] + 1 >= @MaxAttempts THEN 4 ELSE 3 END,
                [ClaimedAt] = NULL
            WHERE [Id] = @Id",
            new
            {
                Id = id,
                Error = error,
                NextAttemptAt = nextAttemptAt,
                MaxAttempts = maxAttempts,
                RedactedBody = NotificationTypeCodes.RedactedBody
            });
    }

    /// <inheritdoc />
    public async Task<int> ReclaimStaleAsync(DateTime claimedBefore, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.ExecuteAsync(@"
            UPDATE [dbo].[NotificationOutbox]
            SET [Status] = 0, [ClaimedAt] = NULL, [NextAttemptAt] = GETUTCDATE()
            WHERE [Status] = 1 AND [ClaimedAt] < @ClaimedBefore",
            new { ClaimedBefore = claimedBefore });
    }

    /// <inheritdoc />
    public async Task<int> DeleteFinishedOlderThanAsync(DateTime cutoffUtc, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Status 2 = Sent, by when it was sent; 4 = Dead, by when it was written (a
        // Dead row has no SentAt). The same window for every notification type.
        //
        // In batches below SQL Server's lock-escalation threshold (5,000 locks): the
        // first sweep after Dead rows joined may meet a large backlog, and one
        // statement over it would take a table lock that holds up every enqueue,
        // a sign-in's own notice included.
        var total = 0;
        int deleted;
        do
        {
            deleted = await connection.ExecuteAsync(new CommandDefinition(@"
                DELETE TOP (@BatchSize) FROM [dbo].[NotificationOutbox]
                WHERE ([Status] = 2 AND [SentAt] < @CutoffUtc)
                   OR ([Status] = 4 AND [CreatedAt] < @CutoffUtc)",
                new { CutoffUtc = cutoffUtc, BatchSize = SweepBatchSize },
                cancellationToken: cancellationToken));
            total += deleted;
        }
        while (deleted == SweepBatchSize);

        return total;
    }

    /// <inheritdoc />
    public async Task<bool> HasDueWorkAsync(CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.ExecuteScalarAsync<bool>(@"
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM [dbo].[NotificationOutbox]
                WHERE [Status] IN (0, 3) AND [NextAttemptAt] <= GETUTCDATE()
            ) THEN 1 ELSE 0 END");
    }

    /// <summary>
    /// The unusual-sign-in email's hour floor (S25, ARR-0801): the newest rows only, through
    /// <c>IX_NotificationOutbox_CreatedAt</c>, then the type, the recipient and the status on
    /// those few. A Dead row (4: retries exhausted) never reached its owner, so it holds nothing.
    /// </summary>
    internal const string MessageSinceSql = @"
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM [dbo].[NotificationOutbox]
                WHERE [CreatedAt] >= @Since
                  AND [NotificationTypeCode] = @NotificationTypeCode
                  AND [RecipientUserId] = @RecipientUserId
                  AND [Status] <> 4
            ) THEN 1 ELSE 0 END";

    /// <inheritdoc />
    /// <remarks>
    /// The caller's deadline goes to the connection and the command, and no command timeout
    /// is set: the deadline is the one budget. The window's start goes as <c>DATETIME2</c>, so
    /// a row written in the same millisecond is never rounded out of it.
    /// </remarks>
    public async Task<bool> HasMessageSinceAsync(
        string notificationTypeCode,
        Guid recipientUserId,
        DateTime sinceUtc,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var parameters = new DynamicParameters();
        parameters.Add("Since", sinceUtc, DbType.DateTime2);
        parameters.Add("NotificationTypeCode", notificationTypeCode, DbType.String, size: 100);
        parameters.Add("RecipientUserId", recipientUserId);

        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            MessageSinceSql, parameters, cancellationToken: cancellationToken));
    }

    /// <inheritdoc />
    public async Task<(IReadOnlyList<NotificationOutboxListItem> Messages, int TotalCount)> GetPagedAsync(
        int pageNumber,
        int pageSize,
        NotificationDeliveryStatus? status,
        NotificationChannelType? channel,
        string? searchTerm,
        string? sortBy,
        SortDirection sortDirection,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // What a person can find is what they can see: the search reads the shown subject,
        // never the stored one.
        var fromAndWhere = $@"
            FROM [dbo].[NotificationOutbox] o
            LEFT JOIN [dbo].[Applications] a ON a.[Id] = o.[ApplicationId]
            WHERE (@Status IS NULL OR o.[Status] = @Status)
              AND (@Channel IS NULL OR o.[Channel] = @Channel)
              AND (@SearchTerm IS NULL
                   OR o.[Recipient] LIKE '%' + @SearchTerm + '%'
                   OR o.[NotificationTypeCode] LIKE '%' + @SearchTerm + '%'
                   OR {ShownSubject} LIKE '%' + @SearchTerm + '%')";

        var parameters = new
        {
            Status = (byte?)status,
            Channel = (byte?)channel,
            SearchTerm = string.IsNullOrWhiteSpace(searchTerm) ? null : searchTerm.Trim(),
            Offset = (pageNumber - 1) * pageSize,
            PageSize = pageSize
        };

        var totalCount = await connection.ExecuteScalarAsync<int>(
            $"SELECT COUNT(*) {fromAndWhere}", parameters);

        var orderBy = SortSql.OrderBy(SortColumns, sortBy, sortDirection, "o.[CreatedAt] DESC", "o.[Id]");

        var items = await connection.QueryAsync<ListItemRow>($@"
            SELECT o.[Id], o.[NotificationTypeCode], o.[Channel], o.[ApplicationId],
                   a.[Name] AS ApplicationName, o.[Recipient], o.[RecipientName],
                   o.[RecipientUserId], o.[LanguageCode], o.[TemplateId], o.[TemplateVersionId],
                   o.[TemplateVersionNumber], {ShownSubject} AS [Subject], o.[Status], o.[AttemptCount], o.[NextAttemptAt],
                   o.[SentAt], o.[LastError], o.[CreatedAt], o.[CreatedBy]
            {fromAndWhere}
            ORDER BY {orderBy}
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY",
            parameters);

        return (items.Select(row => row.ToReadModel()).ToList(), totalCount);
    }

    /// <inheritdoc />
    public async Task<NotificationOutboxMessage?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var row = await connection.QueryFirstOrDefaultAsync<OutboxRow>($@"
            SELECT o.[Id], o.[NotificationTypeCode], o.[Channel], o.[ApplicationId], o.[Recipient], o.[RecipientName],
                   o.[RecipientUserId], o.[LanguageCode], o.[TemplateId], o.[TemplateVersionId],
                   o.[TemplateVersionNumber], {ShownSubject} AS [Subject], o.[BodyHtml], o.[BodyText],
                   o.[Status], o.[AttemptCount], o.[NextAttemptAt], o.[ClaimedAt], o.[SentAt], o.[LastError],
                   o.[CreatedAt], o.[CreatedBy]
            FROM [dbo].[NotificationOutbox] o
            WHERE o.[Id] = @Id",
            new { Id = id });

        return row?.ToEntity();
    }

    /// <inheritdoc />
    public async Task<NotificationOutboxStats> GetStatsAsync(CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Status values are the NotificationDeliveryStatus TINYINTs:
        // 0 Pending, 1 Processing, 2 Sent, 3 Retry, 4 Dead. Pending and
        // Processing are both "in flight" to an operator; Retry and Dead are
        // both "did not go out".
        return await connection.QuerySingleAsync<NotificationOutboxStats>(@"
            SELECT
                COUNT(1) AS [Total],
                SUM(CASE WHEN [Status] IN (0, 1) THEN 1 ELSE 0 END) AS [Pending],
                SUM(CASE WHEN [Status] = 2 THEN 1 ELSE 0 END) AS [Sent],
                SUM(CASE WHEN [Status] IN (3, 4) THEN 1 ELSE 0 END) AS [Failed],
                SUM(CASE WHEN [CreatedAt] >= DATEADD(HOUR, -24, GETUTCDATE()) THEN 1 ELSE 0 END) AS [Last24Hours]
            FROM [dbo].[NotificationOutbox]");
    }

    /// <inheritdoc />
    public async Task<bool> RequeueAsync(Guid id, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Only failed messages are retryable; Pending/Processing/Sent are left alone.
        var affected = await connection.ExecuteAsync(@"
            UPDATE [dbo].[NotificationOutbox]
            SET [Status] = 0, [NextAttemptAt] = GETUTCDATE(), [ClaimedAt] = NULL
            WHERE [Id] = @Id AND [Status] IN (3, 4)",
            new { Id = id });

        return affected > 0;
    }

    private record ListItemRow
    {
        public Guid Id { get; init; }
        public string NotificationTypeCode { get; init; } = string.Empty;
        public byte Channel { get; init; }
        public Guid? ApplicationId { get; init; }
        public string? ApplicationName { get; init; }
        public string Recipient { get; init; } = string.Empty;
        public string? RecipientName { get; init; }
        public Guid? RecipientUserId { get; init; }
        public string LanguageCode { get; init; } = string.Empty;
        public Guid? TemplateId { get; init; }
        public Guid? TemplateVersionId { get; init; }
        public int? TemplateVersionNumber { get; init; }
        public string Subject { get; init; } = string.Empty;
        public byte Status { get; init; }
        public int AttemptCount { get; init; }
        public DateTime NextAttemptAt { get; init; }
        public DateTime? SentAt { get; init; }
        public string? LastError { get; init; }
        public DateTime CreatedAt { get; init; }
        public Guid? CreatedBy { get; init; }

        public NotificationOutboxListItem ToReadModel() => new(
            Id, NotificationTypeCode, Channel, ApplicationId, ApplicationName,
            Recipient, RecipientName, RecipientUserId, LanguageCode, TemplateId,
            TemplateVersionId, TemplateVersionNumber, Subject, Status, AttemptCount,
            NextAttemptAt, SentAt, LastError, CreatedAt, CreatedBy);
    }

    private record OutboxRow
    {
        public Guid Id { get; init; }
        public string NotificationTypeCode { get; init; } = string.Empty;
        public byte Channel { get; init; }
        public Guid? ApplicationId { get; init; }
        public string Recipient { get; init; } = string.Empty;
        public string? RecipientName { get; init; }
        public Guid? RecipientUserId { get; init; }
        public string LanguageCode { get; init; } = string.Empty;
        public Guid? TemplateId { get; init; }
        public Guid? TemplateVersionId { get; init; }
        public int? TemplateVersionNumber { get; init; }
        public string Subject { get; init; } = string.Empty;
        public string BodyHtml { get; init; } = string.Empty;
        public string? BodyText { get; init; }
        public byte Status { get; init; }
        public int AttemptCount { get; init; }
        public DateTime NextAttemptAt { get; init; }
        public DateTime? ClaimedAt { get; init; }
        public DateTime? SentAt { get; init; }
        public string? LastError { get; init; }
        public DateTime CreatedAt { get; init; }
        public Guid? CreatedBy { get; init; }

        public NotificationOutboxMessage ToEntity() => new(
            Id,
            NotificationTypeCode,
            (NotificationChannelType)Channel,
            ApplicationId,
            Recipient,
            RecipientName,
            RecipientUserId,
            LanguageCode,
            TemplateId,
            TemplateVersionId,
            TemplateVersionNumber,
            Subject,
            BodyHtml,
            BodyText,
            (NotificationDeliveryStatus)Status,
            AttemptCount,
            NextAttemptAt,
            ClaimedAt,
            SentAt,
            LastError,
            CreatedAt,
            CreatedBy);
    }
}
