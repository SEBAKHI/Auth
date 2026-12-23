using Auth.Domain.Entities;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// OI-114, T17: a forgotten browser loses its sessions and its single sign-on in one transaction, and no other browser
/// of the person loses anything.
/// </summary>
/// <remarks>
/// Deliberate breaks, each verified red: the single sign-on left out of the transaction; ended after its commit; chosen
/// by the sign-in's token alone; chosen by the signature alone; the asking browser's own not spared.
/// </remarks>
public sealed class ForgottenBrowserSqlTests
{
    private const string Agent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36";
    private const string OtherAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:145.0) Gecko/20100101 Firefox/145.0";

    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Asking = Guid.NewGuid();
    private static readonly string Lost = UserKnownDevice.ComputeHash("lost", "Chrome", "Windows");

    /// <summary>One live single sign-on, as the database answers it.</summary>
    private sealed record Browser(Guid Id, string? DeviceId, string? DeviceInfo, bool SignedInHere, bool IsCurrent);

    private static Browser Row(string? deviceId, string? agent = Agent, bool signedInHere = false, bool isCurrent = false) =>
        new(Guid.NewGuid(), deviceId, agent, signedInHere, isCurrent);

    private static RecordingDbConnectionFactory Database(Func<RecordedCommand, bool>? failing, params object[] live) => new(
        affectedRows: 1,
        rowFor: command => command.CommandText.Contains("[SignedInHere]", StringComparison.Ordinal) && live.Length > 0
            ? new RowSet(live)
            : null,
        throwOn: command => failing?.Invoke(command) == true ? new TimeoutException() : null);

    private static bool EndsABrowser(RecordedCommand command) =>
        command.CommandText.Contains("UPDATE t", StringComparison.Ordinal)
        && command.CommandText.Contains("[IdpSessions]", StringComparison.Ordinal);

    private static Task Forget(IDbConnectionFactory db) =>
        new UserSessionRepository(db).TerminateBrowserAsync(Owner, Lost, Asking, "device_forgotten", CancellationToken.None);

    [Fact]
    public async Task T17_TheSessionsEnd_ThenTheSingleSignOn_AndBothAreOneTransaction()
    {
        var db = Database(null, Row("lost"));

        await Forget(db);

        db.Statements.Should().HaveCount(3).And.OnlyContain(command => command.InTransaction);
        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeTrue();

        var sessions = db.Statements[0];
        sessions.CommandText.Should().Contain("FROM [dbo].[UserSessions] t").And.Contain("t.[DeviceHash] = @DeviceHash")
            .And.Contain("OUTPUT", "one statement ends them all and says which");
        sessions.Parameters["DeviceHash"].Should().Be(Lost);
        sessions.Parameters["Reason"].Should().Be("device_forgotten");
        EndsABrowser(db.Statements[2]).Should().BeTrue();
    }

    [Fact]
    public async Task T17_WhichSingleSignOnIsTheBrowsers()
    {
        var bySignature = Row("lost");
        var bySignIn = Row("the same browser at another address of the platform", signedInHere: true);
        var db = Database(
            null,
            bySignature,
            bySignIn,
            Row("another machine"),
            Row("lost", OtherAgent),
            Row(deviceId: null),
            Row("lost", isCurrent: true),
            Row("the asking browser", signedInHere: true, isCurrent: true));

        await Forget(db);

        var ended = db.Statements.Single(EndsABrowser);
        ended.Parameters.Where(parameter => parameter.Value is Guid).Select(parameter => (Guid)parameter.Value!)
            .Should().BeEquivalentTo([Owner, bySignature.Id, bySignIn.Id], "every other browser of the person keeps its own");
    }

    [Fact]
    public async Task T17_TheBrowsersOfThePerson_AreReadWithWhoeverAsks()
    {
        var db = Database(null);

        await Forget(db);

        var read = db.Statements.Should().HaveCount(2, "with nothing to end, nothing more is written").And.Subject.Last();
        read.CommandText.Should().Contain("FROM [dbo].[IdpSessions] i WITH (FORCESEEK ([IX_IdpSessions_UserId] ([UserId])))")
            .And.Contain("i.[RevokedAt] IS NULL")
            .And.Contain("t.[ApplicationId] IS NULL", "an application can run somewhere else than the browser its code came from")
            .And.NotContain("t.[RevokedAt]", "the browser's sessions may have ended before it is forgotten");
        read.Parameters["UserId"].Should().Be(Owner);
        read.Parameters["DeviceHash"].Should().Be(Lost);
        read.Parameters["CurrentSessionId"].Should().Be(Asking);
    }

    [Fact]
    public async Task T17_ASingleSignOnThatCannotEnd_LeavesTheSessionsAsTheyWere()
    {
        var db = Database(EndsABrowser, Row("lost"));

        await FluentActions.Awaiting(() => Forget(db)).Should().ThrowAsync<TimeoutException>();

        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeFalse();
    }
}
