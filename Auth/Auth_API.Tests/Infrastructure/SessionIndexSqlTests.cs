using System.Text.RegularExpressions;
using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// OI-114, E3: every statement about one person's sessions names the index of that person. Left to choose, the database
/// may read them through the index of the application or of the expiry, where everyone's sessions are, and an act of one
/// person then waits for a row of another.
/// </summary>
/// <remarks>
/// Deliberate breaks, verified red: the name taken out of one statement, out of the procedure, and out of the second of
/// the two places where the limit's statement names the table.
/// </remarks>
public sealed class SessionIndexSqlTests
{
    private static readonly Guid Owner = Guid.NewGuid();

    private static readonly Dictionary<string, Func<IDbConnectionFactory, Task>> Acts = new()
    {
        ["every session ends"] = db => Sessions(db).TerminateAllForUserAsync(Owner, "r", CancellationToken.None),
        ["the other sessions end"] = db => Sessions(db).TerminateOtherSessionsAsync(Owner, Guid.NewGuid(), "r", CancellationToken.None),
        ["one session ends"] = db => Sessions(db).TerminateAsync(Guid.NewGuid(), Owner, "r", CancellationToken.None),
        ["an application's sessions end"] = db =>
            Sessions(db).TerminateForUserAndApplicationAsync(Owner, Guid.NewGuid(), "r", CancellationToken.None),
        ["the sessions beyond the limit end"] = db => Sessions(db).TerminateBeyondLimitAsync(Owner, 3, "r", CancellationToken.None),
        ["every session ends, and every browser with it"] = db =>
            Sessions(db).TerminateWithBrowsersAsync(Owner, new SessionEnding(Guid.NewGuid(), "r"), CancellationToken.None),
        ["a browser is forgotten"] = db =>
            Sessions(db).TerminateBrowserAsync(Owner, "hash", Guid.NewGuid(), "r", CancellationToken.None),
        ["the list"] = db => Sessions(db).GetActiveSessionsForUserAsync(Owner, null, SortDirection.Desc, CancellationToken.None),
        ["the count"] = db => Sessions(db).GetActiveSessionPressureAsync(Owner, CancellationToken.None),
        ["a password change"] = db => PasswordActSqlTests.Users(db).ChangePasswordAsync(
            PasswordActSqlTests.Account(Owner), "new-hash", new SessionEnding(Guid.NewGuid(), "r"), CancellationToken.None),
        ["a password reset"] = db => PasswordActSqlTests.Users(db).ResetPasswordAsync(
            Owner, Guid.NewGuid(), "new-hash", new SessionEnding(null, "r"), CancellationToken.None),
        ["a password removal"] = db => PasswordActSqlTests.Users(db).RemovePasswordAsync(
            Owner, "read-hash", new SessionEnding(Guid.NewGuid(), "r"), CancellationToken.None),
    };

    public static TheoryData<string> EveryAct => [.. Acts.Keys];

    [Theory]
    [MemberData(nameof(EveryAct))]
    public async Task OnePersonsSessions_AreFoundByTheirOwnIndex(string name)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, rowFor: command =>
            command.CommandText.Contains("COUNT(*)", StringComparison.Ordinal)
                ? new { Count = 1, EarliestExpiry = (DateTime?)DateTime.UtcNow }
                : AccountLookDoubles.Row(command));

        await Acts[name](db);

        var statement = db.Statements.Single(command => command.CommandText.Contains("FROM [dbo].[UserSessions]", StringComparison.Ordinal)).CommandText;
        var named = Regex.Count(statement, @"(?:FROM|JOIN) \[dbo\]\.\[UserSessions\]");
        named.Should().BePositive();
        Regex.Count(statement, @"(?:FROM|JOIN) \[dbo\]\.\[UserSessions\](?: \[?\w+\]?)? WITH \(FORCESEEK \(\[IX_UserSessions_UserId\] \(\[UserId\]\)\)\)")
            .Should().Be(named, "each place that names the table is read by the person's index");
        Regex.Count(statement, @"\[UserId\] = @UserId").Should().BeGreaterThanOrEqualTo(named);
        statement.Should().Contain("[EndedAt] IS NULL", "the index holds live rows alone");
    }

    /// <summary>The procedure of "sign out everywhere" ends the person's sessions by the same index.</summary>
    [Fact]
    public void TheProcedure_FindsThePersonsSessions_ByTheirOwnIndex() =>
        File.ReadAllText(ApiSourceScan.DatabaseScripts().Single(path => Path.GetFileName(path) == "sp_RevokeAllUserTokens.sql"))
            .Should().MatchRegex(
                @"FROM \[dbo\]\.\[UserSessions\] s WITH \(FORCESEEK \(\[IX_UserSessions_UserId\] \(\[UserId\]\)\)\)\s+WHERE s\.\[UserId\] = @UserId\s+AND s\.\[EndedAt\] IS NULL;");

    /// <summary>A browser's signature moves on the person's live sessions alone, by the index of that person's browsers.</summary>
    [Fact]
    public async Task AMovedBrowserSignature_ReachesThePersonsLiveSessions_ByTheirOwnIndex()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, scalarFor: _ => true);

        await new UserKnownDeviceRepository(db).AdoptLegacySignatureAsync(Owner, "old", "new", DateTime.UtcNow, CancellationToken.None);

        var statement = db.Statements.Single(command => command.CommandText.Contains("[UserSessions]", StringComparison.Ordinal)).CommandText;
        statement.Should().Contain("WITH (FORCESEEK ([IX_UserSessions_DeviceHash] ([UserId])))")
            .And.Contain("s.[EndedAt] IS NULL");
    }

    /// <summary>
    /// The database refuses a whole statement that names an index it does not have, or one whose filter the statement
    /// does not repeat: renamed in the table's file alone, it would fail only when a person signs out.
    /// </summary>
    [Theory]
    [InlineData("IX_UserSessions_UserId", "[UserId]")]
    [InlineData("IX_UserSessions_DeviceHash", "[UserId], [DeviceHash]")]
    public void TheIndexesNamed_AreDeclaredByTheTable_WithThePersonFirst(string index, string columns)
    {
        var table = File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables", "Authentication", "UserSessions.sql"));

        table.Should().MatchRegex(
            $@"CREATE NONCLUSTERED INDEX \[{index}\]\s+ON \[dbo\]\.\[UserSessions\] ?\({Regex.Escape(columns)}[^)]*\)[^;]*WHERE \[EndedAt\] IS NULL");
    }

    /// <summary>The indexes the code and the procedures name are the two above, and no other.</summary>
    [Fact]
    public void NoOtherIndexOfTheTable_IsNamed()
    {
        ApiSourceScan.ProductionSources().Select(source => source.Source)
            .Concat(ApiSourceScan.DatabaseScripts().Select(File.ReadAllText))
            .SelectMany(text => Regex.Matches(text, @"FORCESEEK \(\[(?<name>IX_UserSessions_\w+)\]").Select(match => match.Groups["name"].Value))
            .Distinct()
            .Should().BeEquivalentTo(["IX_UserSessions_UserId", "IX_UserSessions_DeviceHash"]);
    }

    /// <summary>
    /// A hint names a column only where its parameter arrives in the column's own type: the ids. A text column kept as
    /// CHAR is compared with an NVARCHAR parameter, which cannot be sought by, and the database then refuses the whole
    /// statement each time it runs.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the browser's signature named in its index's hint.</remarks>
    [Fact]
    public void AHint_NamesAnIdAlone()
    {
        var columns = ApiSourceScan.ProductionSources().Select(source => source.Source)
            .Concat(ApiSourceScan.DatabaseScripts().Select(File.ReadAllText))
            .SelectMany(text => Regex.Matches(text, @"FORCESEEK ?\(\[\w+\] ?\((?<columns>[^)]*)\)").Select(match => match.Groups["columns"].Value))
            .ToList();

        columns.Should().HaveCountGreaterThan(5);
        columns.Distinct().Should().BeEquivalentTo(["[UserId]", "[Id]"]);
    }

    /// <summary>
    /// Two acts of one person revoke the same token at the same instant: both take its row before its index entries.
    /// One that reached the row through an entry a revocation removes would wait for the other while the other waited
    /// for it, and the database would fail one of the two acts.
    /// </summary>
    /// <remarks>
    /// Deliberate breaks, verified red: the tokens of a session, or of an application, revoked by that index; their list
    /// read with locks; the person's index taken out of a statement that moves or revokes tokens of one person.
    /// </remarks>
    [Fact]
    public async Task APersonsTokens_AreRevokedByTheirRow_NeverThroughAnEntryTheRevocationRemoves()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        await new RefreshTokenRepository(db).RevokeBySessionIdAsync(Guid.NewGuid(), null, "r", CancellationToken.None);
        await new RefreshTokenRepository(db).RevokeAllForApplicationAsync(Guid.NewGuid(), null, "r", CancellationToken.None);
        await new RefreshTokenRepository(db).RevokeForUserAndApplicationAsync(Owner, Guid.NewGuid(), null, "r", CancellationToken.None);
        await new RefreshTokenRepository(db).RevokeByDeviceAsync(Owner, "device", null, "r", CancellationToken.None);
        await new RefreshTokenRepository(db).RelinkIdpSessionAsync(Owner, Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None);
        await new RefreshTokenRepository(db).RelinkApplicationChainsAsync(Owner, Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None);
        var procedure = File.ReadAllText(ApiSourceScan.DatabaseScripts().Single(path =>
            Path.GetFileName(path) == "sp_RevokeAllUserTokens.sql"));

        foreach (var (statement, entry) in new[] { (db.Statements[0].CommandText, "[SessionId]"), (db.Statements[1].CommandText, "[ApplicationId]") })
        {
            var write = statement[statement.IndexOf("UPDATE t SET", StringComparison.Ordinal)..];
            statement[..^write.Length].Should().Contain("[RefreshTokens] WITH (READUNCOMMITTED)", "a plain read holds the entry while it waits for the row");
            write.Should().Contain("t WITH (FORCESEEK ([PK_RefreshTokens] ([Id])))").And.Contain("WHERE t.[RevokedAt] IS NULL");
            write[write.IndexOf("FROM @Left", StringComparison.Ordinal)..].Should().NotContain(entry);
        }

        db.Statements.Should().HaveCount(6);
        db.Statements.Skip(2).Should().OnlyContain(statement =>
            statement.CommandText.Contains("[RefreshTokens] t WITH (FORCESEEK ([IX_RefreshTokens_UserId] ([UserId])))\n", StringComparison.Ordinal)
            || statement.CommandText.Contains("[RefreshTokens] t WITH (FORCESEEK ([IX_RefreshTokens_UserId] ([UserId])))\r\n", StringComparison.Ordinal));
        procedure.Should().Contain("[RefreshTokens] t WITH (FORCESEEK ([IX_RefreshTokens_UserId] ([UserId])))");

        var table = File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables", "Authentication", "RefreshTokens.sql"));
        table.Should().Contain("CONSTRAINT [PK_RefreshTokens] PRIMARY KEY CLUSTERED ([Id])")
            .And.MatchRegex(@"INDEX \[IX_RefreshTokens_UserId\]\s+ON \[dbo\]\.\[RefreshTokens\] \(\[UserId\]\);");
    }

    /// <summary>
    /// A person's browsers are ended by the index of the person, which holds the live ones alone: each revocation removes
    /// the entry it was found by, so every one of them, the sweep of unused ones included, must come by that entry.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the name taken out of each of the three.</remarks>
    [Fact]
    public async Task APersonsBrowsers_AreEnded_ByTheirOwnIndex()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var browsers = new IdpSessionRepository(db);
        await browsers.RevokeAllForUserExceptAsync(Owner, null, CancellationToken.None);
        await browsers.UpdateAsync(
            Auth.Domain.Entities.IdpSession.Create(
                Guid.NewGuid(), Owner, "hash", persistent: true, TimeSpan.FromDays(1), DateTime.UtcNow, null, null),
            CancellationToken.None);
        await browsers.EndIdleBrowserSessionsAsync(DateTime.UtcNow, DateTime.UtcNow, CancellationToken.None);

        db.Statements.Should().HaveCount(3);
        db.Statements.Take(2).Should().OnlyContain(statement =>
            statement.CommandText.Contains("[IdpSessions] t WITH (FORCESEEK ([IX_IdpSessions_UserId] ([UserId])))", StringComparison.Ordinal)
            && statement.CommandText.Contains("WHERE t.[UserId] = @UserId", StringComparison.Ordinal));
        db.Statements[2].CommandText.Should().Contain("[IdpSessions] t WITH (INDEX ([IX_IdpSessions_UserId]))");
        db.Statements.Should().OnlyContain(statement =>
            statement.CommandText.Contains("t.[RevokedAt] IS NULL", StringComparison.Ordinal), "the index holds live rows alone");

        File.ReadAllText(Path.Combine(
                ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables", "Authentication", "IdpSessions.sql"))
            .Should().MatchRegex(
                @"INDEX \[IX_IdpSessions_UserId\]\s+ON \[dbo\]\.\[IdpSessions\] ?\(\[UserId\][^)]*\)[^;]*WHERE \[RevokedAt\] IS NULL",
                "the database refuses a whole statement that names an index it does not have");
    }

    /// <summary>
    /// The reason of an ending can be an administrator's own words, longer than its column. It is cut to it: a longer one
    /// would fail the statement, and the sessions would stay.
    /// </summary>
    [Fact]
    public async Task AReasonLongerThanItsColumn_IsCut_AndTheSessionsStillEnd()
    {
        var reason = new string('r', 600);
        var db = OwnerLockTests.Database();

        await Sessions(db).TerminateAllForUserAsync(Owner, reason, CancellationToken.None);
        await Sessions(db).TerminateOtherSessionsAsync(Owner, Guid.NewGuid(), reason, CancellationToken.None);
        await Sessions(db).TerminateAsync(Guid.NewGuid(), Owner, reason, CancellationToken.None);
        await new RefreshTokenRepository(db).RevokeAllForUserAsync(Owner, null, reason, CancellationToken.None);
        await new RefreshTokenRepository(db).RevokeBySessionIdAsync(Guid.NewGuid(), null, reason, CancellationToken.None);
        await new RefreshTokenRepository(db).RevokeAllWithBrowsersAsync(Owner, null, null, reason, CancellationToken.None);

        db.Statements.Where(command => !command.CommandText.Contains("[IdpSessions]", StringComparison.Ordinal)).Select(command => ((string)(command.Parameters.GetValueOrDefault("Reason") ?? command.Parameters["ReasonRevoked"])!).Length)
            .Should().Equal([100, 100, 100, 100, 200, 100]);
    }

    private static UserSessionRepository Sessions(IDbConnectionFactory db) => new(db);
}
