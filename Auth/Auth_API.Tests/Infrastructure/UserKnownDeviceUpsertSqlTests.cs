using Auth.Domain.Entities;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// S25 PR A (AD3): <c>LastAlertSentAt</c> is stamped exactly when the new-device
/// notice is due, and the notice belongs to the request whose INSERT created the row.
/// A request that loses the race reaches the UPDATE after the winner's insert; it sends
/// nothing, so it must stamp nothing.
/// </summary>
/// <remarks>Deliberate break: put <c>[LastAlertSentAt]</c> back into the UPDATE. Red.</remarks>
public class UserKnownDeviceUpsertSqlTests
{
    private static readonly DateTime AlertAt = new(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ARefreshedRow_IsNeverStamped()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var inserted = await new UserKnownDeviceRepository(db).UpsertAsync(
            UserKnownDevice.Create(Guid.NewGuid(), "hash", "Chrome on Windows", AlertAt), CancellationToken.None);

        inserted.Should().BeFalse("the row already existed: this request did not discover the device");
        var update = db.Commands.Should().ContainSingle().Subject;
        LockSql.Normalize(update.CommandText).Should().StartWith("UPDATE d SET LastSeenAt = @LastSeenAt")
            .And.Contain("FROM dbo.UserKnownDevices d");
        update.CommandText.Should().NotContain("LastAlertSentAt");
    }

    [Fact]
    public async Task LosingTheInsertToAConcurrentSignIn_StampsNothing()
    {
        // Both requests missed the UPDATE; the other one inserted first, so this INSERT
        // meets the unique key and folds into a sighting.
        var db = new RecordingDbConnectionFactory(
            affectedRows: 0,
            throwOn: command => command.CommandText.Contains("INSERT INTO", StringComparison.Ordinal)
                ? SqlExceptions.WithNumber(2627)
                : null);

        var inserted = await new UserKnownDeviceRepository(db).UpsertAsync(
            UserKnownDevice.Create(Guid.NewGuid(), "hash", "Chrome on Windows", AlertAt), CancellationToken.None);

        inserted.Should().BeFalse("the other request discovered the device");
        var fold = db.Commands[^1];
        LockSql.Normalize(fold.CommandText).Should().StartWith("UPDATE d SET LastSeenAt = @LastSeenAt FROM dbo.UserKnownDevices d");
        fold.CommandText.Should().NotContain("LastAlertSentAt");
    }

    [Fact]
    public async Task TheInsert_CarriesTheStamp()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            affectedFor: command => command.CommandText.Contains("UPDATE", StringComparison.Ordinal) ? 0 : 1);

        var inserted = await new UserKnownDeviceRepository(db).UpsertAsync(
            UserKnownDevice.Create(Guid.NewGuid(), "hash", "Chrome on Windows", AlertAt), CancellationToken.None);

        inserted.Should().BeTrue();
        db.Commands.Should().HaveCount(2);
        var insert = db.Commands[1];
        insert.CommandText.Should().Contain("INSERT INTO [dbo].[UserKnownDevices]");
        insert.Parameters["LastAlertSentAt"].Should().Be(AlertAt);
    }
}
