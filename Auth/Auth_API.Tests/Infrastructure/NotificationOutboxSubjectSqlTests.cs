using Auth.Application.Notifications;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// OI-342: a code or a link in a message's subject is not shown on the page of sent messages, is not found by a
/// search there, and does not stay in the table once the bodies are gone. The test project has no database, so
/// the statement is the unit (as the other SQL-text tests here).
/// </summary>
/// <remarks>
/// Deliberate breaks, one for each: read, search or keep the stored subject instead of the shown one.
/// </remarks>
public class NotificationOutboxSubjectSqlTests
{
    private const string Stored = "ELSE o.Subject END";

    /// <summary>The rule as the statements carry it, from its first word to its last.</summary>
    private static string Shown(string sql)
    {
        var start = sql.IndexOf("CASE WHEN o.NotificationTypeCode IN (", StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, "the statement carries the rule");
        return sql[start..(sql.IndexOf(Stored, start, StringComparison.Ordinal) + Stored.Length)];
    }

    [Fact]
    public async Task TheRule_ShowsTheSubjectOfASensitiveType_OnlyWhenItsTemplateNamesNoSecret()
    {
        var rule = Shown(await DetailSql());

        rule.Should().StartWith(
            "CASE WHEN o.NotificationTypeCode IN ("
            + string.Join(", ", NotificationTypeCodes.SensitiveContentCodes.Order(StringComparer.Ordinal).Select(code => $"N'{code}'"))
            + ") AND NOT EXISTS ( SELECT 1 FROM dbo.NotificationTemplateTranslations t "
            + "WHERE t.VersionId = o.TemplateVersionId AND t.LanguageCode = o.LanguageCode AND ");
        foreach (var name in SecretVariables.Links.Concat(SecretVariables.Codes))
        {
            rule.Should().Contain($"UPPER(t.Subject COLLATE Latin1_General_100_BIN2) NOT LIKE N'%{name.ToUpperInvariant()}%'");
        }

        rule.Should().EndWith($") THEN N'{LockSql.Normalize(NotificationTypeCodes.RedactedBody)}' {Stored}");
    }

    [Fact]
    public async Task TheDetail_ShowsTheSubjectByTheRule_AndReadsNoOther()
    {
        var sql = await DetailSql();

        sql.Should().Contain($"{Shown(sql)} AS Subject,");
        sql.Replace(Shown(sql), string.Empty).Should().NotContain("o.Subject").And.NotContain("*");
    }

    [Fact]
    public async Task TheList_ShowsAndSearchesTheSubjectByTheRule_AndReadsNoOther()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0);

        await new NotificationOutboxRepository(db).GetPagedAsync(
            1, 20, null, null, "482915", null, SortDirection.Desc, CancellationToken.None);

        db.Commands.Should().HaveCount(2, "the rows are counted, then read");
        foreach (var sql in db.Commands.Select(command => LockSql.Normalize(command.CommandText)))
        {
            sql.Should().Contain($"OR {Shown(sql)} LIKE '%' + @SearchTerm + '%'");
            sql.Replace(Shown(sql), string.Empty).Should().NotContain("o.Subject");
        }

        var page = LockSql.Normalize(db.LastCommand!.CommandText);
        page.Should().Contain($"{Shown(page)} AS Subject,");
    }

    [Fact]
    public async Task ASentMessage_KeepsOfItsSubjectWhatIsShown_WhereItsBodiesGo()
    {
        var sql = await SqlOf(repository => repository.MarkSentAsync(Guid.NewGuid(), redactBody: true, CancellationToken.None));

        sql.Should().Contain($"BodyText = @RedactedBody, Subject = {Shown(sql)} FROM dbo.NotificationOutbox o WHERE o.Id = @Id");
    }

    [Fact]
    public async Task ADeadLetter_KeepsOfItsSubjectWhatIsShown_AndARetryKeepsItAll()
    {
        var sql = await SqlOf(repository => repository.MarkFailedAsync(
            Guid.NewGuid(), "SMTP down", DateTime.UtcNow, maxAttempts: 5, redactBody: true, CancellationToken.None));

        sql.Should().Contain($"Subject = CASE WHEN AttemptCount + 1 >= @MaxAttempts THEN {Shown(sql)} ELSE Subject END,");
    }

    [Fact]
    public async Task AnOrdinaryType_KeepsItsSubject()
    {
        var sent = await SqlOf(repository => repository.MarkSentAsync(Guid.NewGuid(), redactBody: false, CancellationToken.None));
        var failed = await SqlOf(repository => repository.MarkFailedAsync(
            Guid.NewGuid(), "SMTP down", DateTime.UtcNow, maxAttempts: 5, redactBody: false, CancellationToken.None));

        sent.Should().NotContain("Subject");
        failed.Should().NotContain("Subject");
    }

    private static Task<string> DetailSql() =>
        SqlOf(repository => repository.GetByIdAsync(Guid.NewGuid(), CancellationToken.None));

    private static async Task<string> SqlOf(Func<NotificationOutboxRepository, Task> act)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        await act(new NotificationOutboxRepository(db));
        return LockSql.Normalize(db.Commands.Should().ContainSingle().Subject.CommandText);
    }
}
