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
/// owner's id in its name; a count under a range lock added to another repository; a revocation that is not on the list.
/// </remarks>
public sealed class OwnerLockTests
{
    private static readonly Guid Owner = Guid.Parse("7d0c1a52-3b64-4f0e-9a5d-2f1e6c8b9a01");
    private const string OwnersLock = "Auth.Owner:7d0c1a52-3b64-4f0e-9a5d-2f1e6c8b9a01";

    /// <param name="Act">The act, for <see cref="Owner"/>.</param>
    /// <param name="Statements">What it runs under the lock, in order: a part of each statement.</param>
    /// <param name="ReadsAfter">Reads it makes once the transaction has ended.</param>
    private sealed record Site(Func<IDbConnectionFactory, Task> Act, string[] Statements, int ReadsAfter = 0);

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
            ["INSERT INTO [dbo].[TwoFactorChallenges]"],
            ReadsAfter: 1),
        ["a new sign-in ends the older ones"] = new(
            db => Challenges(db).InvalidateAllForUserAsync(Owner, CancellationToken.None),
            ["UPDATE t SET"]),
        ["every open challenge ends"] = new(
            db => Challenges(db).InvalidateEveryPurposeForUserAsync(Owner, CancellationToken.None),
            ["UPDATE t SET"]),
        ["the budget of codes returns"] = new(
            db => Challenges(db).RestoreEmailCodeSendBudgetAsync(Owner, CancellationToken.None),
            ["UPDATE t SET"]),
        ["an administrator's reset"] = new(
            db => new TwoFactorStateStore(db, passkeySchema: PasskeyTestDoubles.Schema(present: true)).TryResetAsync(Owner, Guid.NewGuid(), CancellationToken.None),
            ["[TwoFactorChallenges]", "[TwoFactorAuth]", "[UserPasskeys]", "[Users]"]),
    };

    public static TheoryData<string> EverySite => [.. Sites.Keys];

    [Theory]
    [MemberData(nameof(EverySite))]
    public async Task TheOwnersLock_ComesFirst_AndHoldsUntilTheActIsCommitted(string name)
    {
        var site = Sites[name];
        var db = Database();

        await site.Act(db);

        var held = db.Commands.Take(db.Commands.Count - site.ReadsAfter).ToList();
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

    /// <summary>Every act succeeds, unless <paramref name="failing"/> names the command that does not.</summary>
    private static RecordingDbConnectionFactory Database(Func<RecordedCommand, bool>? failing = null) => new(
        affectedRows: 1,
        rowFor: command => command.CommandText.Contains("SELECT TOP (1)", StringComparison.Ordinal)
            ? new { Id = Guid.NewGuid(), UserId = Owner, TokenHash = "hash", Purpose = (byte)TwoFactorChallengePurpose.EmailDisable }
            : null,
        throwOn: command => failing?.Invoke(command) == true ? new TimeoutException() : null);

    private static UserPasskeyRepository Passkeys(IDbConnectionFactory db) => new(db, PasskeyTestDoubles.Schema(present: true));

    private static TwoFactorChallengeRepository Challenges(IDbConnectionFactory db) => new(db);
}
