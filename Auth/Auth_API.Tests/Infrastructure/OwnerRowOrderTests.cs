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
/// for it.
/// </summary>
/// <remarks>
/// Deliberate breaks, each verified red: the account's flag written before the session in either of the two binds of an
/// authenticator app; the open second steps ended after the sessions; the browsers ended after the account's row.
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
    private sealed record Site(Func<IDbConnectionFactory, Task> Act, string[] Rows);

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
        var rows = Written(string.Join(";\n", db.Commands.Where(command => command.InTransaction).Select(command => command.CommandText)));
        rows.Should().Equal(Sites[name].Rows);
        rows.Should().BeEquivalentTo(Order.Where(rows.Contains), options => options.WithStrictOrdering(), "one order for every act");
    }

    [Fact]
    public void TheEmergencyScript_TakesTheRowsInTheOneOrder()
    {
        Written(BreakGlassScript.Build("someone@example.org").Value)
            .Should().Equal([Factor, Passkeys, Sessions, Tokens, Idp, Account]);
    }

    [Fact]
    public void TheFirstAdministratorsScript_TakesTheRowsInTheOneOrder()
    {
        Written(SeededAdministratorBootstrap.Build(Email.Create("someone@example.org").Value, "$argon2id$hash"))
            .Should().Equal([Challenges, Sessions, Tokens, Idp, Account]);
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

    /// <summary>The tables of <see cref="Order"/> the statements write, in order; a table written twice in a row once.</summary>
    private static List<string> Written(string sql)
    {
        sql = Regex.Replace(sql, @"--[^\r\n]*", " ")
            .Replace("EXEC [dbo].[sp_CreateRefreshToken]", "INSERT INTO [dbo].[RefreshTokens]", StringComparison.Ordinal)
            .Replace("EXEC [dbo].[sp_RevokeAllUserTokens]", Procedure("sp_RevokeAllUserTokens"), StringComparison.Ordinal);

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
