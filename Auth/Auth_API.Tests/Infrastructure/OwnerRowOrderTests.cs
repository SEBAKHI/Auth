using System.Text.RegularExpressions;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;
using Auth_Setup;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// OI-114, E9: every transaction that touches two of these tables takes their rows in one order, and the account's own
/// row last. A refresh holds its session's row and then needs the account's, for the foreign key of the token it stores:
/// a transaction that held the account's row and waited for that session would wait for the refresh, and the refresh
/// for it. A read waits as a write does: a transaction that has written one of these tables reads no earlier one it has
/// not written, not even inside the same statement. A read that takes no lock (READUNCOMMITTED) waits for nobody.
/// </summary>
/// <remarks>
/// Deliberate breaks, each verified red: the account's flag written before the session in either of the two binds of an
/// authenticator app; the open second steps ended after the sessions; the browsers ended after the account's row; the
/// refresh tokens read inside the statement that upgrades the browser.
/// </remarks>
public sealed class OwnerRowOrderTests
{
    private const string Challenges = "TwoFactorChallenges", Factor = "TwoFactorAuth", Passkeys = "UserPasskeys",
        Sessions = "UserSessions", Tokens = "RefreshTokens", Idp = "IdpSessions", Account = "Users";

    private static readonly string[] Order = [Challenges, Factor, Passkeys, Sessions, Tokens, Idp, Account];

    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly SessionUpgrade Upgrade = new(
        Guid.NewGuid(), FakeCredentialHasher.CandidatesOf(CredentialPurpose.IdpSession, "idp"), AuthenticationMethods.Totp);

    private static readonly SecondFactorProof Totp = SecondFactorProof.Totp(59_313_872);
    private static readonly SecondFactorProof Emailed = SecondFactorProof.EmailCode(Guid.NewGuid(), "seen");

    /// <param name="Act">The act, for <see cref="Owner"/>.</param>
    /// <param name="Rows">The tables of <see cref="Order"/> it writes, in order, each once in a row.</param>
    /// <param name="LateReads">The exceptions: what it reads too late, as <see cref="ReadTooLate"/> says it.</param>
    private sealed record Site(Func<IDbConnectionFactory, Task> Act, string[] Rows, params string[] LateReads);

    private static readonly Dictionary<string, Site> Sites = new()
    {
        ["a refresh"] = new(
            db => new RefreshTokenRepository(db).TryRotateAsync(Token(), Token(), CancellationToken.None),
            [Sessions, Tokens]),
        ["a refresh that repeats another"] = new(
            db => new RefreshTokenRepository(db).TryCreateSiblingAsync(Token(), CancellationToken.None),
            [Sessions, Tokens]),
        ["a sign-in"] = new(
            db => new UserSessionRepository(db).CreateWithFirstTokenAsync(
                TestHelpers.CreateUserSession(userId: Owner), Token(), SignInPremise.Of(passwordProven: true, null), CancellationToken.None),
            [Sessions, Tokens]),
        ["every session ends, and every token with it"] = new(
            db => new RefreshTokenRepository(db).RevokeAllForUserAsync(Owner, Owner, "r", CancellationToken.None),
            [Sessions, Tokens]),
        ["every session ends, and every browser with it"] = new(
            db => new UserSessionRepository(db).TerminateWithBrowsersAsync(Owner, new SessionEnding(null, "r"), CancellationToken.None),
            [Sessions, Idp]),
        ["a browser is forgotten"] = new(
            db => new UserSessionRepository(db).TerminateBrowserAsync(Owner, "hash", null, "r", CancellationToken.None),
            [Sessions, Idp]),
        ["every session, token and browser ends"] = new(
            db => new RefreshTokenRepository(db).RevokeAllWithBrowsersAsync(Owner, null, Owner, "r", CancellationToken.None),
            [Sessions, Tokens, Idp]),
        ["a password is changed"] = new(
            db => PasswordActSqlTests.Users(db).ChangePasswordAsync(
                PasswordActSqlTests.Account(Owner), "new-hash", new SessionEnding(null, "r"), CancellationToken.None),
            [Challenges, Sessions, Idp, Account]),
        ["a password is reset"] = new(
            db => PasswordActSqlTests.Users(db).ResetPasswordAsync(
                Owner, Guid.NewGuid(), "new-hash", new SessionEnding(null, "r"), CancellationToken.None),
            [Challenges, Sessions, Idp, Account]),
        ["a password is removed"] = new(
            db => PasswordActSqlTests.Users(db).RemovePasswordAsync(
                Owner, "read-hash", new SessionEnding(null, "r"), CancellationToken.None),
            [Challenges, Sessions, Idp, Account]),
        ["the authenticator app is switched on"] = new(
            db => Factors(db).TryEnableAsync(Owner, "v2:secret", "[]", 1, Guid.NewGuid(), Upgrade, CancellationToken.None),
            [Factor, Sessions, Idp, Account]),
        ["the authenticator app replaces the emailed code"] = new(
            db => Factors(db).TryReplaceEmailCodeWithTotpAsync(Owner, Emailed, "v2:secret", "[]", 1, null, Upgrade, CancellationToken.None),
            [Challenges, Factor, Sessions, Idp, Account]),
        ["the authenticator app is switched off"] = new(
            db => Factors(db).TryDisableAsync(Owner, Totp, keepWhilePasskeysLive: false, CancellationToken.None),
            [Factor, Account]),
        ["the emailed code is switched on"] = new(
            db => Factors(db).TryBindEmailCodeAsync(new(Owner, Guid.NewGuid(), "seen", null, "[]"), CancellationToken.None),
            [Challenges, Factor, Account]),
        ["the emailed code is switched off"] = new(
            db => Factors(db).TryRemoveEmailCodeAsync(Owner, Emailed, CancellationToken.None),
            [Challenges, Factor, Account]),
        ["an administrator's reset"] = new(
            db => Factors(db).TryResetAsync(Owner, Guid.NewGuid(), CancellationToken.None),
            [Challenges, Factor, Passkeys, Account]),
        ["a sign-in's second step is passed"] = new(
            db => Factors(db).TryCommitLoginAsync(Guid.NewGuid(), Owner, Totp, CancellationToken.None),
            [Challenges, Factor]),
        // The one exception, older than this rule: its INSERT asks, only while email is off, whether another factor stands.
        ["a passkey is added"] = new(
            db => new UserPasskeyRepository(db, PasskeyTestDoubles.Schema(present: true)).TryCreateAsync(
                PasskeyTestDoubles.Live(Owner, DateTime.UtcNow), 10, null, Guid.NewGuid(), true, CancellationToken.None),
            [Passkeys], "TwoFactorAuth after UserPasskeys"),
        ["the second factor is proven inside a session"] = new(
            db => Factors(db).TryCommitStepUpAsync(Owner, Totp, Upgrade, CancellationToken.None),
            [Factor, Sessions, Idp]),
        ["a person proves themself again inside a session"] = new(
            db => Factors(db).TryCommitSessionProofAsync(
                Owner, new SessionProofCommit(Upgrade, DateTime.UtcNow, secondFactor: Emailed), CancellationToken.None),
            [Challenges, Factor, Sessions, Idp]),
    };

    public static TheoryData<string> EverySite => [.. Sites.Keys];

    [Theory]
    [MemberData(nameof(EverySite))]
    public async Task TheRows_AreTakenInTheOneOrder_TheAccountLast(string name)
    {
        var db = OwnerLockTests.Database();

        await Sites[name].Act(db);

        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeTrue();
        var sql = string.Join(";\n", db.Commands.Where(command => command.InTransaction).Select(command => command.CommandText));
        var rows = Written(sql);
        rows.Should().Equal(Sites[name].Rows);
        rows.Should().BeEquivalentTo(Order.Where(rows.Contains), options => options.WithStrictOrdering(), "one order for every act");
        ReadTooLate(sql).Should().Equal(Sites[name].LateReads, "a read waits for a row as a write does");
    }

    /// <summary>The check of the reads, on statements made for it: what it must see, and what it must leave alone.</summary>
    [Theory]
    [InlineData("UPDATE [dbo].[IdpSessions] SET [A] = 1 WHERE [Id] IN (SELECT rt.[B] FROM [dbo].[RefreshTokens] rt)", "RefreshTokens after IdpSessions")]
    [InlineData("UPDATE [dbo].[IdpSessions] SET [A] = 1; SELECT 1 FROM [dbo].[RefreshTokens] t WITH (FORCESEEK)", "RefreshTokens after IdpSessions")]
    [InlineData("UPDATE u SET [A] = 1 FROM [dbo].[Users] u JOIN [dbo].[UserSessions] s ON s.[UserId] = u.[Id]", "UserSessions after Users")]
    [InlineData("SELECT 1 FROM [dbo].[RefreshTokens] t; UPDATE [dbo].[IdpSessions] SET [A] = 1", null)]
    [InlineData("UPDATE [dbo].[IdpSessions] SET [A] = 1; SELECT 1 FROM [dbo].[RefreshTokens] t WITH (READUNCOMMITTED, FORCESEEK)", null)]
    [InlineData("UPDATE [dbo].[UserSessions] SET [A] = 1; UPDATE [dbo].[IdpSessions] SET [A] = 1; SELECT 1 FROM [dbo].[UserSessions]", null)]
    [InlineData("UPDATE [dbo].[UserSessions] SET [A] = 1 WHERE EXISTS (SELECT 1 FROM [dbo].[Users])", null)]
    public void ALateRead_IsSeen(string sql, string? expected) =>
        ReadTooLate(sql).Should().Equal(expected is null ? [] : [expected]);

    [Fact]
    public void TheEmergencyScript_TakesTheRowsInTheOneOrder()
    {
        var script = BreakGlassScript.Build("someone@example.org").Value;

        Written(script).Should().Equal([Factor, Passkeys, Sessions, Tokens, Idp, Account]);
        ReadTooLate(script).Should().BeEmpty();
    }

    [Fact]
    public void TheFirstAdministratorsScript_TakesTheRowsInTheOneOrder()
    {
        var script = SeededAdministratorBootstrap.Build(Email.Create("someone@example.org").Value, "$argon2id$hash");

        Written(script).Should().Equal([Challenges, Sessions, Tokens, Idp, Account]);
        ReadTooLate(script).Should().BeEmpty();
    }

    /// <summary>
    /// The final destruction holds the account's row from its first statement on purpose: only a deleted account is
    /// destroyed, and no session of one is live. Its sessions still go before their tokens, as a refresh takes them.
    /// </summary>
    [Fact]
    public void TheFinalDestruction_DeletesTheSessionsBeforeTheirTokens()
    {
        var source = File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth.Infrastructure", "Persistence", "UserRepository.cs"));

        var sessions = source.IndexOf("DELETE FROM [dbo].[UserSessions]", StringComparison.Ordinal);
        sessions.Should().BePositive();
        source.IndexOf("DELETE FROM [dbo].[RefreshTokens]", StringComparison.Ordinal).Should().BeGreaterThan(sessions);
    }

    /// <summary>
    /// T8: the sweeps that reach a live person's rows yield, so when one and a person's act each hold what the other
    /// waits for, the database fails the sweep, which runs again. The rest of a sweep reaches rows no act takes any more:
    /// those already revoked. What ends the idle browsers of everybody yields too: it runs before the limit is saved, so
    /// the administrator saves again.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the priority taken out of each.</remarks>
    [Fact]
    public async Task TheSweeps_YieldToPeople()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        await new UserSessionRepository(db).MarkExpiredSessionsEndedAsync(100, CancellationToken.None);
        await new TwoFactorChallengeRepository(db).CleanupExpiredAsync(DateTime.UtcNow, 100, CancellationToken.None);
        await new RefreshTokenRepository(db).CleanupExpiredAsync(DateTime.UtcNow, 100, CancellationToken.None);
        await new IdpSessionRepository(db).CleanupExpiredAsync(DateTime.UtcNow, 100, CancellationToken.None);
        await new IdpSessionRepository(db).EndIdleBrowserSessionsAsync(DateTime.UtcNow, DateTime.UtcNow, CancellationToken.None);

        bool Yields(RecordedCommand command) =>
            command.CommandText.TrimStart().StartsWith("SET DEADLOCK_PRIORITY LOW;", StringComparison.Ordinal);
        db.Commands.Should().HaveCount(7);
        db.Commands.Where(command => !Yields(command)).Should().HaveCount(2)
            .And.OnlyContain(command => command.CommandText.Contains("WHERE [RevokedAt] IS NOT NULL", StringComparison.Ordinal));
    }

    private static readonly Regex Write = new(
        @"\b(?:UPDATE|INSERT\s+INTO|DELETE\s+FROM|MERGE(?:\s+INTO)?)\s+(?:\[dbo\]\.\[(?<table>\w+)\]|\[?(?<alias>\w+)\]?\s+SET\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A table read, unless its hints say it takes no lock.
    private static readonly Regex LockingRead = new(
        @"\b(?:FROM|JOIN)\s+\[dbo\]\.\[(?<table>\w+)\](?!(?:\s+(?:AS\s+)?(?!WITH\b)\[?\w+\]?)?\s+WITH\s*\([^)]*\bREADUNCOMMITTED\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The tables of <see cref="Order"/> read with locks while a later one is written already, in an earlier statement or
    /// in the same one, except those the statements have written themselves: "the table after the later one".
    /// </summary>
    private static List<string> ReadTooLate(string sql)
    {
        var written = new HashSet<string>();
        var late = new List<string>();
        foreach (var statement in Expanded(sql).Split(';'))
        {
            written.UnionWith(Written(statement));
            var last = Order.LastOrDefault(written.Contains);
            late.AddRange(LockingRead.Matches(statement)
                .Select(read => read.Groups["table"].Value)
                .Where(table => Order.Contains(table) && !written.Contains(table)
                    && Array.IndexOf(Order, table) < Array.IndexOf(Order, last))
                .Select(table => $"{table} after {last}"));
        }

        return late;
    }

    /// <summary>The statements without their comments, and with what the procedures they call do.</summary>
    private static string Expanded(string sql) => Regex.Replace(sql, @"--[^\r\n]*", " ")
        .Replace("EXEC [dbo].[sp_CreateRefreshToken]", "INSERT INTO [dbo].[RefreshTokens]", StringComparison.Ordinal)
        .Replace("EXEC [dbo].[sp_RevokeAllUserTokens]", Procedure("sp_RevokeAllUserTokens"), StringComparison.Ordinal);

    /// <summary>The tables of <see cref="Order"/> the statements write, in order; a table written twice in a row once.</summary>
    private static List<string> Written(string sql)
    {
        sql = Expanded(sql);

        var tables = new List<string>();
        foreach (System.Text.RegularExpressions.Match write in Write.Matches(sql))
        {
            var table = write.Groups["table"].Success
                ? write.Groups["table"].Value
                : Regex.Match(
                    sql[write.Index..],
                    $@"\bFROM\s+\[dbo\]\.\[(?<table>\w+)\]\s+(?:AS\s+)?\[?{write.Groups["alias"].Value}\]?\b",
                    RegexOptions.IgnoreCase).Groups["table"].Value;
            table.Should().NotBeEmpty("every write must name the table it is of");

            if (Order.Contains(table) && tables.LastOrDefault() != table)
            {
                tables.Add(table);
            }
        }

        return tables;
    }

    private static string Procedure(string name) => Regex.Replace(
        File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "StoredProcedures", "Authentication", $"{name}.sql")),
        @"--[^\r\n]*", " ");

    private static Auth.Domain.Entities.RefreshToken Token() =>
        TestHelpers.CreateRefreshToken(userId: Owner, sessionId: Guid.NewGuid());

    private static TwoFactorStateStore Factors(IDbConnectionFactory db) =>
        new(db, passkeySchema: PasskeyTestDoubles.Schema(present: true));
}
