using Auth.Domain.Enums;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// S25 PR A (AD11): the retention sweep deletes finished mail, delivered and
/// dead-lettered alike. A Dead row holds the same rendered recipient data as a Sent
/// one, and used to stay until the account was deleted. The test project has no
/// database, so the statement is the unit (as the other SQL-text tests here).
/// </summary>
/// <remarks>
/// Deliberate break: keep the statement to <c>[Status] = 2</c>. The Dead assertions turn red.
/// </remarks>
public class NotificationOutboxSweepSqlTests
{
    private static async Task<string> SweepSql(DateTime cutoff)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 3);

        var deleted = await new NotificationOutboxRepository(db).DeleteFinishedOlderThanAsync(cutoff, CancellationToken.None);

        deleted.Should().Be(3, "the sweep reports what the statement deleted");
        db.Commands.Should().ContainSingle();
        db.LastCommand!.Parameters["CutoffUtc"].Should().Be(cutoff);
        return LockSql.Normalize(db.LastCommand.CommandText);
    }

    [Fact]
    public async Task SentRows_AreDeletedBySentAt()
    {
        var sql = await SweepSql(new DateTime(2026, 6, 9, 0, 0, 0, DateTimeKind.Utc));

        sql.Should().StartWith("DELETE TOP (@BatchSize) FROM dbo.NotificationOutbox WHERE");
        sql.Should().Contain($"(Status = {(byte)NotificationDeliveryStatus.Sent} AND SentAt < @CutoffUtc)");
    }

    [Fact]
    public async Task DeadRows_AreDeletedByCreatedAt_TheyHaveNoSentAt()
    {
        var sql = await SweepSql(new DateTime(2026, 6, 9, 0, 0, 0, DateTimeKind.Utc));

        sql.Should().Contain($"OR (Status = {(byte)NotificationDeliveryStatus.Dead} AND CreatedAt < @CutoffUtc)");
    }

    [Fact]
    public async Task ABacklog_IsDeletedInBatches_UntilOneComesBackShort()
    {
        // The first sweep after Dead rows joined may meet a large backlog: batches stay
        // below lock escalation, so the table is never locked against new mail.
        var answers = new Queue<int>([NotificationOutboxRepository.SweepBatchSize, NotificationOutboxRepository.SweepBatchSize, 7]);
        var db = new RecordingDbConnectionFactory(affectedRows: 0, affectedFor: _ => answers.Dequeue());

        var deleted = await new NotificationOutboxRepository(db).DeleteFinishedOlderThanAsync(
            new DateTime(2026, 6, 9, 0, 0, 0, DateTimeKind.Utc), CancellationToken.None);

        deleted.Should().Be((2 * NotificationOutboxRepository.SweepBatchSize) + 7);
        db.Commands.Should().HaveCount(3);
        db.Commands.Should().OnlyContain(c => (int)c.Parameters["BatchSize"]! == NotificationOutboxRepository.SweepBatchSize);
        NotificationOutboxRepository.SweepBatchSize.Should().BeLessThan(5000, "SQL Server escalates to a table lock at about 5,000 locks");
    }

    [Fact]
    public async Task UnfinishedRows_AreNeverSwept_WhateverTheirAge()
    {
        var sql = await SweepSql(new DateTime(2026, 6, 9, 0, 0, 0, DateTimeKind.Utc));

        // Only the two finished statuses appear; Pending, Processing and Retry rows
        // still have a delivery ahead of them.
        var statuses = System.Text.RegularExpressions.Regex.Matches(sql, @"Status = (\d+)")
            .Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
        statuses.Should().BeEquivalentTo(
            [(int)NotificationDeliveryStatus.Sent, (int)NotificationDeliveryStatus.Dead]);
        sql.Should().NotContain("TypeCode", "the window is the same for every notification type");
    }
}
