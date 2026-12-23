using System.Data;
using Auth.Domain.Entities;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// OI-305, T6: the two conditions the ledger's rules rest on, as the statements carry them.
/// Rule 3: adoption takes only a row first seen before the identifier header shipped, and the
/// probe, the DELETE and the UPDATE all say so, inside one transaction. Rule 2: the stamp of a
/// platform sign-in without an identifier refuses a row already stamped inside the floor, so of
/// two such sign-ins only one sends the notice.
/// </summary>
/// <remarks>
/// Deliberate breaks, each seen red: drop the <c>FirstSeenAt</c> condition from the probe; send
/// the cutoff without <c>DbType.DateTime2</c>; drop the floor condition from the stamp.
/// </remarks>
public class UserKnownDeviceRuleSqlTests
{
    private const string FirstSeenCondition = "AND [FirstSeenAt] < @FirstSeenBefore";

    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateTime AlertedAt = new(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>The database, answering the two probes: the older row's, then the current one's.</summary>
    private static RecordingDbConnectionFactory Database(bool legacyExists, bool currentExists) => new(
        affectedRows: 1,
        scalarFor: command => command.CommandText.Contains("@LegacyHash", StringComparison.Ordinal)
            ? legacyExists
            : currentExists);

    private static Task<bool> Adopt(RecordingDbConnectionFactory db) =>
        new UserKnownDeviceRepository(db).AdoptLegacySignatureAsync(
            UserId, "legacy", "current", UserKnownDevice.IdentifierHeaderShippedAtUtc, CancellationToken.None);

    [Fact]
    public async Task TheProbe_TakesOnlyARowFirstSeenBeforeTheCutoff_SentAsDateTime2()
    {
        var db = Database(legacyExists: true, currentExists: false);

        (await Adopt(db)).Should().BeTrue();

        var probe = db.Statements[0];
        probe.CommandText.Should().Contain("[DeviceHash] = @LegacyHash").And.Contain(FirstSeenCondition);
        probe.Parameters["FirstSeenBefore"].Should().Be(UserKnownDevice.IdentifierHeaderShippedAtUtc);
        probe.ParameterTypes["FirstSeenBefore"].Should().Be(DbType.DateTime2, "Dapper's default DATETIME rounds to about 3 ms");
        db.Commands.Should().OnlyContain(c => c.InTransaction, "the decision and the writes are one transaction");
    }

    [Fact]
    public async Task TheRename_CarriesTheSameCondition()
    {
        var db = Database(legacyExists: true, currentExists: false);

        await Adopt(db);

        var rename = db.Commands.Single(c => c.CommandText.Contains("SET [DeviceHash] = @CurrentHash", StringComparison.Ordinal)
            && c.CommandText.Contains("[dbo].[UserKnownDevices]", StringComparison.Ordinal));
        rename.CommandText.Should().Contain(FirstSeenCondition);
        db.LastTransaction!.Committed.Should().BeTrue();
    }

    [Fact]
    public async Task TheDelete_CarriesTheSameCondition()
    {
        // The current signature is already there: the older row goes instead of moving.
        var db = Database(legacyExists: true, currentExists: true);

        await Adopt(db);

        var delete = db.Commands.Single(c => c.CommandText.Contains("DELETE FROM [dbo].[UserKnownDevices]", StringComparison.Ordinal));
        delete.CommandText.Should().Contain(FirstSeenCondition);
    }

    [Fact]
    public async Task NoRowBeforeTheCutoff_AdoptsNothing_AndRefilesNoSession()
    {
        var db = Database(legacyExists: false, currentExists: false);

        (await Adopt(db)).Should().BeFalse();

        db.Statements.Should().ContainSingle("the probe alone: no write, no session re-filed");
        db.LastTransaction!.RolledBack.Should().BeTrue();
    }

    /// <summary>
    /// REVIEW 201, F2: the probe found the older row, but a concurrent adoption or "forget this
    /// device" took it before the write. Nothing moved, so nothing was adopted: the answer is
    /// false, the transaction rolls back and no session is re-filed. Answering true sent the
    /// builder down the silent adoption path with no row written.
    /// </summary>
    [Theory]
    [InlineData(false)] // the rename finds nothing
    [InlineData(true)]  // the delete finds nothing
    public async Task AWriteThatMovedNoRow_AdoptsNothing_AndRefilesNoSession(bool currentExists)
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            scalarFor: command => command.CommandText.Contains("@LegacyHash", StringComparison.Ordinal)
                && command.CommandText.Contains("EXISTS", StringComparison.Ordinal)
                && !command.CommandText.Contains("@CurrentHash", StringComparison.Ordinal)
                    ? true
                    : currentExists,
            affectedFor: command => command.CommandText.Contains("[dbo].[UserKnownDevices]", StringComparison.Ordinal)
                && !command.CommandText.Contains("EXISTS", StringComparison.Ordinal)
                    ? 0
                    : 1);

        (await Adopt(db)).Should().BeFalse("the older row was gone by the time of the write");

        db.Statements.Should().HaveCount(3, "the two probes and the write that moved nothing");
        db.Commands.Should().NotContain(c => c.CommandText.Contains("[dbo].[UserSessions]", StringComparison.Ordinal));
        db.LastTransaction!.RolledBack.Should().BeTrue();
        db.LastTransaction.Committed.Should().BeFalse();
    }

    /// <summary>
    /// OI-114: forgetting a browser takes its entry in the person's index first, exclusive from the start, as a sign-in of
    /// that browser does, so neither stops the other. And it reaches nobody else's row.
    /// </summary>
    /// <remarks>Deliberate breaks, each verified red: the name of the index taken out; the exclusive lock taken out.</remarks>
    [Fact]
    public async Task TheForgetting_TakesThePersonsEntryFirst_AndNobodyElsesRow()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var deviceId = Guid.NewGuid();

        (await new UserKnownDeviceRepository(db).DeleteAsync(UserId, deviceId, CancellationToken.None)).Should().BeTrue();

        var delete = db.Commands.Should().ContainSingle().Subject;
        delete.CommandText.Should()
            .Contain("FROM [dbo].[UserKnownDevices] d WITH (XLOCK, INDEX ([UQ_UserKnownDevices_UserDevice]))")
            .And.Contain("WHERE d.[UserId] = @UserId AND d.[Id] = @Id");
        delete.Parameters["UserId"].Should().Be(UserId);
        delete.Parameters["Id"].Should().Be(deviceId);

        File.ReadAllText(Path.Combine(
                ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables", "Authentication", "UserKnownDevices.sql"))
            .Should().Contain(
                "CONSTRAINT [UQ_UserKnownDevices_UserDevice] UNIQUE ([UserId], [DeviceHash])",
                "the database refuses a whole statement that names an index it does not have");
    }

    /// <summary>
    /// OI-114: what marks a browser as seen, or as told, finds it by the person's index, whatever the size of the table, as
    /// the forgetting does; and it marks that one browser of that person.
    /// </summary>
    /// <remarks>Deliberate break, verified red for each of the three: the name of the index taken out.</remarks>
    [Fact]
    public async Task WhatMarksABrowser_FindsItByThePersonsIndex()
    {
        // The first UPDATE finds no row and another sign-in inserts first, so the second one runs too.
        var db = new RecordingDbConnectionFactory(
            affectedRows: 0,
            throwOn: command => command.CommandText.Contains("INSERT INTO", StringComparison.Ordinal)
                ? SqlExceptions.WithNumber(2627)
                : null);
        var devices = new UserKnownDeviceRepository(db);

        await devices.UpsertAsync(UserKnownDevice.Create(UserId, "signature", "Chrome on Windows", AlertedAt), CancellationToken.None);
        await devices.StampAlertAsync(UserId, "signature", AlertedAt, AlertedAt.AddHours(-1), CancellationToken.None);

        var marks = db.Commands.Where(c => !c.CommandText.Contains("INSERT INTO", StringComparison.Ordinal)).ToList();
        marks.Should().HaveCount(3).And.OnlyContain(c =>
            LockSql.Normalize(c.CommandText).Contains(
                "FROM dbo.UserKnownDevices d WITH (INDEX (UQ_UserKnownDevices_UserDevice)) WHERE d.UserId = @UserId AND d.DeviceHash = @DeviceHash",
                StringComparison.Ordinal));
        marks.Should().OnlyContain(c => UserId.Equals(c.Parameters["UserId"]) && "signature".Equals(c.Parameters["DeviceHash"]));
    }

    [Fact]
    public async Task TheStamp_RefusesARowStampedInsideTheFloor()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var stamped = await new UserKnownDeviceRepository(db).StampAlertAsync(
            UserId, "signature", AlertedAt, AlertedAt.AddHours(-1), CancellationToken.None);

        stamped.Should().BeTrue();
        var update = db.Commands.Should().ContainSingle().Subject;
        update.CommandText.Should().Contain("SET [LastAlertSentAt] = @AlertedAt")
            .And.Contain("d.[UserId] = @UserId AND d.[DeviceHash] = @DeviceHash")
            .And.Contain("AND (d.[LastAlertSentAt] IS NULL OR d.[LastAlertSentAt] <= @FloorStartsAt)");
        update.Parameters["AlertedAt"].Should().Be(AlertedAt);
        update.Parameters["FloorStartsAt"].Should().Be(AlertedAt.AddHours(-1));
        update.ParameterTypes["AlertedAt"].Should().Be(DbType.DateTime2);
        update.ParameterTypes["FloorStartsAt"].Should().Be(DbType.DateTime2);
    }

    [Fact]
    public async Task AStampThatChangedNoRow_SaysSo()
    {
        // The other sign-in stamped first: the condition refused this one.
        var db = new RecordingDbConnectionFactory(affectedRows: 0);

        var stamped = await new UserKnownDeviceRepository(db).StampAlertAsync(
            UserId, "signature", AlertedAt, AlertedAt.AddHours(-1), CancellationToken.None);

        stamped.Should().BeFalse();
    }
}
