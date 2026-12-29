using System.Text.RegularExpressions;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;
using FluentAssertions;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// OI-341, R12: every act that counts one owner's rows to decide, changes all of them or revokes one of them holds one
/// lock with the owner's name. Acts of one owner at the same moment are then decided one after the other: none is failed
/// by the database, and none passes a limit.
/// </summary>
/// <remarks>
/// Deliberate breaks, verified red: the lock taken out of one site; taken after the statement in one site; another
/// owner's id in its name; a count under a range lock added to another repository; a revocation that is not on the list;
/// an ending of a session, or of a browser's single sign-on, that is not on its list (OI-114); the browsers ended
/// outside the transaction of the act that ends their person's sessions, the forgotten one included; a mailed code tried
/// or stored without the lock (OI-346).
/// </remarks>
public sealed class OwnerLockTests
{
    private static readonly Guid Owner = Guid.Parse("7d0c1a52-3b64-4f0e-9a5d-2f1e6c8b9a01");
    private const string OwnersLock = "Auth.Owner:7d0c1a52-3b64-4f0e-9a5d-2f1e6c8b9a01";

    /// <param name="Act">The act, for <see cref="Owner"/>.</param>
    /// <param name="Statements">What it runs under the lock, in order: a part of each statement.</param>
    private sealed record Site(Func<IDbConnectionFactory, Task> Act, string[] Statements);

    private static readonly Dictionary<string, Site> Sites = new()
    {
        ["a saved view"] = new(
            db => new UserListViewRepository(db).TryCreateAsync(
                UserListView.Create(Owner, "Mine", "status=Active", "{}", false, DateTime.UtcNow).Value, 50, CancellationToken.None),
            ["INSERT INTO [dbo].[UserListViews]"]),
        ["a machine key"] = new(
            db => new ApplicationMachineKeyRepository(db).TryCreateAsync(
                ApplicationMachineKey.Create(Owner, "kid", "{}", "key", Guid.NewGuid(), DateTime.UtcNow).Value, 3, CancellationToken.None),
            ["INSERT INTO [dbo].[ApplicationMachineKeys]"]),
        ["a new passkey, its emailed code included"] = new(
            db => Passkeys(db).TryCreateAsync(
                PasskeyTestDoubles.Live(Owner, DateTime.UtcNow), 10, Guid.NewGuid(), Guid.NewGuid(), true, CancellationToken.None),
            ["[TwoFactorBindCodes]", "INSERT INTO [dbo].[UserPasskeys]"]),
        ["the removal that keeps the last passkey"] = new(
            db => Passkeys(db).TryRevokeUnlessLastAsync(
                Owner, Guid.NewGuid(), PasskeyTestDoubles.RpId, PasskeyRemovalReasons.User, Owner, CancellationToken.None),
            ["UPDATE [dbo].[UserPasskeys]"]),
        ["the recent passkeys a password change revokes"] = new(
            db => Passkeys(db).RevokeRegisteredAfterAsync(
                Owner, DateTime.UtcNow, PasskeyRemovalReasons.PasswordChange, Owner, CancellationToken.None),
            ["FROM [dbo].[UserPasskeys] p"]),
        ["the removal of a passkey"] = new(
            db => Passkeys(db).TryRevokeAsync(
                Owner, Guid.NewGuid(), PasskeyTestDoubles.RpId, PasskeyRemovalReasons.User, Owner, CancellationToken.None),
            ["UPDATE [dbo].[UserPasskeys]"]),
        ["the revocation of a machine key"] = new(
            db => new ApplicationMachineKeyRepository(db).TryRevokeAsync(
                ApplicationMachineKey.Create(Owner, "kid", "{}", "key", Guid.NewGuid(), DateTime.UtcNow).Value, CancellationToken.None),
            ["UPDATE [dbo].[ApplicationMachineKeys]"]),
        ["an application's deletion"] = new(
            db => new ApplicationRepository(db).DeleteAsync(Owner, Guid.NewGuid(), CancellationToken.None),
            ["[Applications]", "[ApiKeys]", "[WebhookKeys]", "[ApplicationMachineKeys]"]),
        ["the authenticator app switched off"] = new(
            db => new TwoFactorStateStore(db).TryDisableAsync(
                Owner, SecondFactorProof.Totp(1), keepWhilePasskeysLive: false, CancellationToken.None),
            ["DELETE FROM [dbo].[TwoFactorAuth]", "[Users]"]),
        ["the sending of a code"] = new(
            db => Challenges(db).TryReserveEmailCodeSendAsync(
                new EmailCodeSendReservation(Guid.NewGuid(), Owner, TwoFactorChallengePurpose.SignIn, "mac", 10, true, 100, 60, 3, 10),
                CancellationToken.None),
            ["UPDATE c SET"]),
        ["a challenge opened if none is live"] = new(
            db => Challenges(db).GetOrOpenLiveAsync(
                TwoFactorChallenge.Create(Owner, "hash", null, purpose: TwoFactorChallengePurpose.EmailDisable), CancellationToken.None),
            ["INSERT INTO [dbo].[TwoFactorChallenges]"]),
        ["a sign-in opens its second step, and ends the older ones"] = new(
            db => Challenges(db).OpenSignInStepAsync(
                TwoFactorChallenge.Create(Owner, "hash", null), SignInPremise.Of(passwordProven: true, null), CancellationToken.None),
            [AccountLook.Sql, "FROM [dbo].[TwoFactorChallenges] t", "INSERT INTO [dbo].[TwoFactorChallenges]"]),
        ["a sign-in writes its session and its first token"] = new(
            db => Sessions(db).CreateWithFirstTokenAsync(
                TestHelpers.CreateUserSession(userId: Owner), TestHelpers.CreateRefreshToken(userId: Owner),
                SignInPremise.Of(passwordProven: true, null), CancellationToken.None),
            [AccountLook.Sql, "INSERT INTO [dbo].[UserSessions]", "[sp_CreateRefreshToken]"]),
        ["a password is changed"] = new(
            db => PasswordActSqlTests.Users(db).ChangePasswordAsync(
                PasswordActSqlTests.Account(Owner), "new-hash", new SessionEnding(Guid.NewGuid(), "r"), CancellationToken.None),
            [
                AccountLook.Sql, "FROM [dbo].[TwoFactorChallenges] t", "FROM [dbo].[UserSessions] t", "FROM [dbo].[IdpSessions] t",
                "[PasswordHistory]", "UPDATE [dbo].[Users]",
            ]),
        ["a password is reset"] = new(
            db => PasswordActSqlTests.Users(db).ResetPasswordAsync(
                Owner, Guid.NewGuid(), "new-hash", new SessionEnding(null, "r"), CancellationToken.None),
            [
                "[PasswordResetTokens]", "FROM [dbo].[TwoFactorChallenges] t", "FROM [dbo].[UserSessions] t", "FROM [dbo].[IdpSessions] t",
                "[PasswordHistory]", "UPDATE [dbo].[Users]",
            ]),
        ["a password is removed"] = new(
            db => PasswordActSqlTests.Users(db).RemovePasswordAsync(
                Owner, "read-hash", new SessionEnding(Guid.NewGuid(), "r"), CancellationToken.None),
            [
                "FROM [dbo].[TwoFactorChallenges] t", "FROM [dbo].[UserSessions] t", "FROM [dbo].[IdpSessions] t",
                "[PasswordHistory]", "UPDATE [dbo].[Users]",
            ]),
        ["every session ends"] = new(
            db => Sessions(db).TerminateAllForUserAsync(Owner, "r", CancellationToken.None),
            ["FROM [dbo].[UserSessions] t"]),
        ["every other session ends"] = new(
            db => Sessions(db).TerminateOtherSessionsAsync(Owner, Guid.NewGuid(), "r", CancellationToken.None),
            ["FROM [dbo].[UserSessions] t"]),
        ["one session ends"] = new(
            db => Sessions(db).TerminateAsync(Guid.NewGuid(), Owner, "r", CancellationToken.None),
            ["FROM [dbo].[UserSessions] t"]),
        ["a person's sessions of one application end"] = new(
            db => Sessions(db).TerminateForUserAndApplicationAsync(Owner, Guid.NewGuid(), "r", CancellationToken.None),
            ["FROM [dbo].[UserSessions] t"]),
        ["the sessions beyond the limit end"] = new(
            db => Sessions(db).TerminateBeyondLimitAsync(Owner, 3, "r", CancellationToken.None),
            ["UPDATE [s] SET"]),
        ["every session ends, and every token with it"] = new(
            db => new RefreshTokenRepository(db).RevokeAllForUserAsync(Owner, Owner, "r", CancellationToken.None),
            ["[sp_RevokeAllUserTokens]"]),
        ["every session ends, and every browser with it"] = new(
            db => Sessions(db).TerminateWithBrowsersAsync(Owner, new SessionEnding(null, "r"), CancellationToken.None),
            ["FROM [dbo].[UserSessions] t", "FROM [dbo].[IdpSessions] t"]),
        ["every session, token and browser ends"] = new(
            db => new RefreshTokenRepository(db).RevokeAllWithBrowsersAsync(Owner, null, Owner, "r", CancellationToken.None),
            ["[sp_RevokeAllUserTokens]", "FROM [dbo].[IdpSessions] t"]),
        ["a browser is forgotten"] = new(
            db => Sessions(db).TerminateBrowserAsync(Owner, "hash", Guid.NewGuid(), "r", CancellationToken.None),
            ["FROM [dbo].[UserSessions] t", "FROM [dbo].[IdpSessions] i", "FROM [dbo].[IdpSessions] t"]),
        ["a person's browsers end"] = new(
            db => new IdpSessionRepository(db).RevokeAllForUserExceptAsync(Owner, except: null, CancellationToken.None),
            ["FROM [dbo].[IdpSessions] t"]),
        ["one browser ends"] = new(
            db => new IdpSessionRepository(db).UpdateAsync(EndedBrowser(), CancellationToken.None),
            ["FROM [dbo].[IdpSessions] t"]),
        ["a browser's signature moves, and its sessions with it"] = new(
            db => new UserKnownDeviceRepository(db).AdoptLegacySignatureAsync(Owner, "old", "new", DateTime.UtcNow, CancellationToken.None),
            ["[UserKnownDevices]", "[UserKnownDevices]", "DELETE FROM [dbo].[UserKnownDevices]", "FROM [dbo].[UserSessions] s"]),
        ["the budget of codes returns"] = new(
            db => Challenges(db).RestoreEmailCodeSendBudgetAsync(Owner, CancellationToken.None),
            ["UPDATE t SET"]),
        ["an administrator's reset"] = new(
            db => new TwoFactorStateStore(db, passkeySchema: PasskeyTestDoubles.Schema(present: true)).TryResetAsync(Owner, Guid.NewGuid(), CancellationToken.None),
            ["[TwoFactorChallenges]", "[TwoFactorAuth]", "[UserPasskeys]", "[Users]"]),
        ["a code that confirms an address is tried"] = new(
            db => new EmailVerificationTokenRepository(db).TryReserveAttemptAsync(
                TestHelpers.CreateEmailVerificationToken(userId: Owner), 20, CancellationToken.None),
            ["SUM([AttemptCount])", "UPDATE [dbo].[EmailVerificationTokens]"]),
        ["a code that deletes an account is tried"] = new(
            db => new AccountDeletionVerificationRepository(db).TryReserveAttemptAsync(DeletionCode(), 20, CancellationToken.None),
            ["SUM([AttemptCount])", "UPDATE [dbo].[AccountDeletionVerifications]"]),
        ["a code that confirms an address is stored if none is live"] = new(
            db => new EmailVerificationTokenRepository(db).TryCreateAsync(
                TestHelpers.CreateEmailVerificationToken(userId: Owner), CancellationToken.None),
            ["INSERT INTO [dbo].[EmailVerificationTokens]"]),
        ["a code that deletes an account is stored if none is live"] = new(
            db => new AccountDeletionVerificationRepository(db).TryCreateAsync(DeletionCode(), CancellationToken.None),
            ["INSERT INTO [dbo].[AccountDeletionVerifications]"]),
        ["a link that resets a password is stored if none is live"] = new(
            db => new PasswordResetTokenRepository(db).TryCreateAsync(PasswordResetToken.Create(Owner, "hash", 30), CancellationToken.None),
            ["INSERT INTO [dbo].[PasswordResetTokens]"]),
        ["the codes that delete an account end"] = new(
            db => new AccountDeletionVerificationRepository(db).InvalidateAllForUserAsync(Owner, CancellationToken.None),
            ["FROM [dbo].[AccountDeletionVerifications] t"]),
        ["the codes that confirm an address end"] = new(
            db => new EmailVerificationTokenRepository(db).InvalidateAllForUserAsync(Owner, CancellationToken.None),
            ["FROM [dbo].[EmailVerificationTokens] t"]),
        ["the links that reset a password end"] = new(
            db => new PasswordResetTokenRepository(db).InvalidateAllForUserAsync(Owner, CancellationToken.None),
            ["FROM [dbo].[PasswordResetTokens] t"]),
    };

    public static TheoryData<string> EverySite => [.. Sites.Keys];

    [Theory]
    [MemberData(nameof(EverySite))]
    public async Task TheOwnersLock_ComesFirst_AndHoldsUntilTheActIsCommitted(string name)
    {
        var site = Sites[name];
        var db = Database();

        await site.Act(db);

        var held = db.Commands;
        held[0].CommandText.Should().Be(NamedLock.Sql, "the lock is the first thing the transaction holds, so it cannot deadlock");
        held[0].Parameters.Should().ContainSingle().Which.Value.Should().Be(OwnersLock);
        held.Skip(1).Select(command => command.CommandText).Should().SatisfyRespectively(
            site.Statements.Select(part => (Action<string>)(text => text.Should().Contain(part))));
        held.Should().OnlyContain(command => command.InTransaction, "a statement outside the transaction is outside the lock");
        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(EverySite))]
    public async Task WithoutTheLock_NothingIsWritten(string name)
    {
        var db = Database(command => command.CommandText == NamedLock.Sql);

        await FluentActions.Awaiting(() => Sites[name].Act(db)).Should().ThrowAsync<TimeoutException>();

        db.Commands.Should().ContainSingle("nothing runs without the lock");
        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(EverySite))]
    public async Task AnActThatFails_LeavesNothing(string name)
    {
        var last = Sites[name].Statements[^1];
        var db = Database(command => command.CommandText != NamedLock.Sql && command.CommandText.Contains(last, StringComparison.Ordinal));

        await FluentActions.Awaiting(() => Sites[name].Act(db)).Should().ThrowAsync<TimeoutException>();

        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeFalse();
    }

    private const string LiveCode = "[UsedAt] IS NULL AND [ExpiresAt] > SYSUTCDATETIME() AND [AttemptCount] < @MaxAttempts";
    private const string LiveLink = "[UsedAt] IS NULL AND [ExpiresAt] > SYSUTCDATETIME()";

    /// <summary>
    /// OI-346: one statement decides and stores, so requests that arrive together make one code. A code that is used,
    /// expired or out of attempts is not live, so it does not stand in the way of a new one.
    /// </summary>
    [Theory]
    [InlineData("a code that confirms an address is stored if none is live", "EmailVerificationTokens", LiveCode)]
    [InlineData("a code that deletes an account is stored if none is live", "AccountDeletionVerifications", LiveCode)]
    [InlineData("a link that resets a password is stored if none is live", "PasswordResetTokens", LiveLink)]
    public async Task ACode_IsStoredOnlyWhereNoneIsLive_AndTheAnswerSaysWhetherItWas(string name, string table, string live)
    {
        var stored = Database();
        (await (Task<bool>)Sites[name].Act(stored)).Should().BeTrue();

        var insert = stored.Statements.Should().ContainSingle().Which;
        Regex.Replace(insert.CommandText, @"\s+", " ").Should().EndWith(
            $"WHERE NOT EXISTS ( SELECT 1 FROM [dbo].[{table}] WITH (FORCESEEK ([IX_{table}_UserId] ([UserId]))) WHERE [UserId] = @UserId AND {live})");
        insert.Parameters["UserId"].Should().Be(Owner);
        if (live == LiveCode)
        {
            insert.Parameters["MaxAttempts"].Should().Be(5);
        }

        var refused = new RecordingDbConnectionFactory(affectedRows: 0);
        (await (Task<bool>)Sites[name].Act(refused)).Should().BeFalse("nothing was stored, so nothing may be mailed");
    }

    private static readonly Regex CodesOfAnAccount = new("^(?:a|the) (?:code|link)s? that ", RegexOptions.CultureInvariant);

    /// <summary>
    /// OI-346: every statement that reads or ends one account's codes names the account's index. The server is free to
    /// choose the index on [ExpiresAt] otherwise, which holds everybody's live codes. The database refuses the whole
    /// statement when no index has the name, so the table has to declare it, the account first.
    /// </summary>
    [Theory]
    [InlineData("EmailVerificationTokens", 4)]
    [InlineData("AccountDeletionVerifications", 5)]
    [InlineData("PasswordResetTokens", 2)]
    public async Task AnAccountsCodes_AreFoundByItsIndex_WhichTheTableDeclares_WithTheAccountFirst(string table, int statements)
    {
        var db = Database();
        await new EmailVerificationTokenRepository(db).GetValidTokenForUserAsync(Owner, CancellationToken.None);
        await new AccountDeletionVerificationRepository(db).GetLiveAsync(Owner, CancellationToken.None);
        await new AccountDeletionVerificationRepository(db).GetRecentCountAsync(Owner, TimeSpan.FromMinutes(1), CancellationToken.None);
        foreach (var site in Sites.Where(site => CodesOfAnAccount.IsMatch(site.Key)))
        {
            await site.Value.Act(db);
        }

        var found = db.Statements
            .SelectMany(command => Regex.Matches(command.CommandText, $@"\bFROM \[dbo\]\.\[{table}\](?: t)?(?<by>[^\r\n]*)"))
            .Select(from => from.Groups["by"].Value.Trim());
        found.Should().HaveCount(statements).And.OnlyContain(by => by == $"WITH (FORCESEEK ([IX_{table}_UserId] ([UserId])))");
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables", "Security", $"{table}.sql"))
            .Should().MatchRegex($@"CREATE NONCLUSTERED INDEX \[IX_{table}_UserId\]\s+ON \[dbo\]\.\[{table}\] \(\[UserId\]");
    }

    /// <summary>
    /// OI-346: the index of the deletion codes by address holds the live ones alone, so every use of a code rewrites it,
    /// and a read through it can deadlock with a use. The account's index is not touched by a use.
    /// </summary>
    [Fact]
    public async Task TheDeletionCodes_AreReadByTheirAccount_NeverByTheAddress()
    {
        var db = Database();
        var codes = new AccountDeletionVerificationRepository(db);
        await codes.GetLiveAsync(Owner, CancellationToken.None);
        await codes.GetRecentCountAsync(Owner, TimeSpan.FromMinutes(1), CancellationToken.None);

        db.Commands.Should().HaveCount(2);
        db.Commands.Should().OnlyContain(command =>
            command.CommandText.Contains("WHERE [UserId] = @UserId", StringComparison.Ordinal) && Owner.Equals(command.Parameters["UserId"]));
        Regex.Replace(db.Commands[0].CommandText, @"\s+", " ").Should().EndWith($"AND {LiveCode} ORDER BY [CreatedAt] DESC");

        var source = ApiSourceScan.ProductionSources()
            .Single(file => Path.GetFileName(file.File) == "AccountDeletionVerificationRepository.cs").Source;
        Regex.Matches(source, @"\[UserId\]\s*=\s*@UserId").Should().HaveCountGreaterThanOrEqualTo(4, "the text is the one that runs");
        source.Should().NotMatchRegex(@"\[Email\]\s*(?:=|<|>|IN\b|LIKE\b)");
    }

    private static readonly Regex CountUnderRangeLock = new(
        @"\b(?:COUNT|COUNT_BIG|SUM)\s*\((?:(?!\bSELECT\b|\bFROM\b).)*\bFROM\s+\[dbo\]\.\[(?<table>\w+)\](?:\s+(?:AS\s+)?\w+)?\s+WITH\s*\((?<hints>[^)]*\b(?:HOLDLOCK|SERIALIZABLE)\b[^)]*)\)",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>
    /// A range lock is a set of rows taken one after the other, so two acts of one owner can each hold what the other
    /// waits for, and the database fails one of them. The one exemption is the count of the organizations a person
    /// owns: the first statement of its transaction, measured with many people and with one person many times at the
    /// same instant, and none failed.
    /// </summary>
    [Fact]
    public void NoLimit_IsCountedUnderARangeLock()
    {
        ApiSourceScan.ProductionSources()
            .Where(source => source.File.Contains("Auth.Infrastructure", StringComparison.Ordinal))
            .SelectMany(source => CountUnderRangeLock.Matches(source.Source)
                .Select(match => $"{Path.GetFileName(source.File)}: {match.Groups["table"].Value}"))
            .Should().Equal(["OrganizationRepository.cs: Organizations"],
                "a limit of one owner is decided under the owner's lock (NamedLock.RunForOwnerAsync)");
    }

    // An UPDATE up to the end of its string, over the pieces a constant is joined from.
    private static readonly Regex Update = new(
        @"\bUPDATE\b(?:[^""]|""\s*\+\s*[\w.]+\s*\+\s*@?"")*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex OfARevocation = new(@"\bRevokedAt\]?\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex OfACountedTable = new(
        @"\b(?:UserPasskeys|ApplicationMachineKeys)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Member = new(
        @"\b(?:const\s+string|Task(?:<[^=;{}]*?>)?)\s+(?<name>\w+)\s*[=(<]", RegexOptions.CultureInvariant);

    /// <summary>
    /// The live rows of these two tables have indexes of their own, so a revocation takes the row and then its index
    /// entry, while a statement that reads the owner's live rows takes them the other way round. Under the owner's lock
    /// the two never meet.
    /// </summary>
    [Fact]
    public void EveryRevocation_IsOnTheList()
    {
        ApiSourceScan.ProductionSources()
            .Where(source => source.File.Contains("Auth.Infrastructure", StringComparison.Ordinal))
            .SelectMany(source => Update.Matches(source.Source)
                .Where(update => OfARevocation.IsMatch(update.Value) && OfACountedTable.IsMatch(update.Value))
                .Select(update => $"{Path.GetFileName(source.File)}: {Member.Matches(source.Source[..update.Index])[^1].Groups["name"].Value}"))
            .Should().BeEquivalentTo(
            [
                "ApplicationMachineKeyRepository.cs: TryRevokeAsync",
                "ApplicationRepository.cs: DeleteAsync",
                "TwoFactorStateStore.cs: RevokeEveryPasskeyByAdministratorSql",
                "UserPasskeyRepository.cs: RevokeOneSql",
                "UserPasskeyRepository.cs: RevokeRegisteredAfterSql",
            ], "a revocation runs under the owner's lock (NamedLock), and its act needs a row in Sites");
    }

    private static readonly Regex OfAnEnding = new(@"\bEndedAt\]?\s*=(?!=)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// OI-114: a session's row is the judge of its refresh, and an ending takes the row and its entry in the owner's
    /// index, as a revocation above does. The last two of the list have no owner to name, and hold no lock: the sessions
    /// of one application, whoever their person is, and the sweep of those that expired.
    /// </summary>
    [Fact]
    public void EveryEndingOfASession_IsOnTheList()
    {
        ApiSourceScan.ProductionSources()
            .Where(source => source.File.Contains("Auth.Infrastructure", StringComparison.Ordinal))
            .SelectMany(source => Update.Matches(source.Source)
                .Where(update => OfAnEnding.IsMatch(update.Value) && update.Value.Contains("[UserSessions]", StringComparison.OrdinalIgnoreCase))
                .Select(update => $"{Path.GetFileName(source.File)}: {Member.Matches(source.Source[..update.Index])[^1].Groups["name"].Value}"))
            .Should().BeEquivalentTo(
            [
                "UserSessionRepository.cs: EndAllSql",
                "UserSessionRepository.cs: EndOneSql",
                "UserSessionRepository.cs: TerminateBeyondLimitAsync",
                "UserSessionRepository.cs: TerminateForUserAndApplicationAsync",
                "UserSessionRepository.cs: TerminateForApplicationAsync",
                "UserSessionRepository.cs: MarkExpiredSql",
            ], "an ending of one person's sessions runs under the owner's lock (NamedLock), and its act needs a row in Sites");

        ApiSourceScan.DatabaseScripts()
            .Where(path => OfAnEnding.IsMatch(File.ReadAllText(path)))
            .Select(Path.GetFileName)
            .Should().Equal(["sp_RevokeAllUserTokens.sql"], "and its one caller holds the lock (every session ends, and every token with it)");
    }

    private static readonly Regex OfAUse = new(@"\bUsedAt\]?\s*=(?!=)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex OfATableOfCodes = new(
        @"\[(?:EmailVerificationTokens|AccountDeletionVerifications|PasswordResetTokens)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// OI-346: ending an account's codes changes all of its rows, so it runs under the owner's lock as well. The spending
    /// of one link runs inside the act that resets the password.
    /// </summary>
    [Fact]
    public void EveryEndingOfAnAccountsCodes_IsOnTheList()
    {
        ApiSourceScan.ProductionSources()
            .Where(source => source.File.Contains("Auth.Infrastructure", StringComparison.Ordinal))
            .SelectMany(source => Update.Matches(source.Source)
                .Where(update => OfAUse.IsMatch(update.Value) && OfATableOfCodes.IsMatch(update.Value))
                .Select(update => $"{Path.GetFileName(source.File)}: {Member.Matches(source.Source[..update.Index])[^1].Groups["name"].Value}"))
            .Should().BeEquivalentTo(
            [
                "AccountDeletionVerificationRepository.cs: InvalidateAllForUserAsync",
                "EmailVerificationTokenRepository.cs: InvalidateAllForUserAsync",
                "PasswordResetTokenRepository.cs: InvalidateAllForUserAsync",
                "PasswordResetTokenRepository.cs: SpendSql",
            ], "an ending of one account's codes runs under the owner's lock (NamedLock), and its act needs a row in Sites");
    }

    /// <summary>
    /// OI-114: a browser's single sign-on opens sessions, and its revocation removes the entry of the owner's index it
    /// was found by. The last of the list has no owner to name, and holds no lock: the sweep of the sessions left unused,
    /// whoever their person is.
    /// </summary>
    [Fact]
    public void EveryEndingOfABrowsersSession_IsOnTheList()
    {
        ApiSourceScan.ProductionSources()
            .Where(source => source.File.Contains("Auth.Infrastructure", StringComparison.Ordinal))
            .SelectMany(source => Update.Matches(source.Source)
                .Where(update => OfARevocation.IsMatch(update.Value) && update.Value.Contains("[IdpSessions]", StringComparison.OrdinalIgnoreCase))
                .Select(update => $"{Path.GetFileName(source.File)}: {Member.Matches(source.Source[..update.Index])[^1].Groups["name"].Value}"))
            .Should().BeEquivalentTo(
            [
                "IdpSessionRepository.cs: EndOneSql",
                "IdpSessionRepository.cs: EndSql",
                "IdpSessionRepository.cs: EndTheseSql",
                "IdpSessionRepository.cs: EndIdleSql",
            ], "an ending of one person's browsers runs under the owner's lock (NamedLock), and its act needs a row in Sites");
    }

    /// <summary>Every act succeeds, unless <paramref name="failing"/> names the command that does not.</summary>
    internal static RecordingDbConnectionFactory Database(Func<RecordedCommand, bool>? failing = null) => new(
        affectedRows: 1,
        rowFor: command => command.CommandText.Contains("[sp_RevokeAllUserTokens]", StringComparison.Ordinal)
            ? new { RevokedTokenCount = 1 }
            : command.CommandText.Contains("[SignedInHere]", StringComparison.Ordinal)
                ? new { Id = Guid.NewGuid(), DeviceId = (string?)null, DeviceInfo = (string?)null, SignedInHere = true, IsCurrent = false }
                : command.CommandText.Contains("OUTPUT inserted.[AttemptCount]", StringComparison.Ordinal)
                    ? new { AttemptCount = 1 }
                    : IdpLinkDoubles.Row(command) ?? AccountLookDoubles.Row(command),
        throwOn: command => failing?.Invoke(command) == true ? new TimeoutException() : null);

    private static IdpSession EndedBrowser()
    {
        var session = IdpSession.Create(
            Guid.NewGuid(), Owner, "hash", persistent: true, TimeSpan.FromDays(1), DateTime.UtcNow, null, null);
        session.Revoke();
        return session;
    }

    private static AccountDeletionVerification DeletionCode() => AccountDeletionVerification.Create(Owner, "person@example.com", "hash");

    private static UserPasskeyRepository Passkeys(IDbConnectionFactory db) => new(db, PasskeyTestDoubles.Schema(present: true));

    private static TwoFactorChallengeRepository Challenges(IDbConnectionFactory db) => new(db);

    private static UserSessionRepository Sessions(IDbConnectionFactory db) => new(db);
}
