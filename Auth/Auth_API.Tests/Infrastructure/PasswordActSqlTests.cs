using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;
using ErrorOr;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// OI-114, E6: a password is replaced, reset or removed in one transaction with the end of the sessions it opened and of
/// the single sign-on of the browsers that hold them, so all of it happens or none of it does. The lock and the order
/// of the statements: <see cref="OwnerLockTests"/> and <see cref="OwnerRowOrderTests"/>.
/// </summary>
/// <remarks>
/// Deliberate breaks, each verified red: the password and the end of the sessions written apart, in each of the three
/// acts; the password written before the sessions end; the link spent before the transaction; the change's condition
/// taken out. Of T12, each verified red: the browsers ended outside the transaction, then after the account's row, then
/// with no browser spared.
/// </remarks>
public sealed class PasswordActSqlTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Kept = Guid.NewGuid();
    private static readonly DateTime ChangedAt = new DateTime(2026, 11, 3, 9, 15, 27, DateTimeKind.Utc).AddTicks(1234567);

    private static readonly Dictionary<string, Func<UserRepository, SessionEnding, Task<ErrorOr<IReadOnlyList<UserSession>>>>> Acts = new()
    {
        ["change"] = (users, ending) => users.ChangePasswordAsync(Account(Owner, ChangedAt), "new-hash", ending, CancellationToken.None),
        ["reset"] = (users, ending) => users.ResetPasswordAsync(Owner, Guid.NewGuid(), "new-hash", ending, CancellationToken.None),
        ["removal"] = (users, ending) => users.RemovePasswordAsync(Owner, "read-hash", ending, CancellationToken.None),
    };

    public static TheoryData<string> EveryAct => [.. Acts.Keys];

    /// <summary>The same three, and the two that end a person's sessions with no password to write (T12).</summary>
    private static readonly Dictionary<string, Func<IDbConnectionFactory, SessionEnding, Task>> Endings =
        new(Acts.Select(act => KeyValuePair.Create<string, Func<IDbConnectionFactory, SessionEnding, Task>>(
            act.Key, (db, ending) => act.Value(Users(db), ending))))
        {
            ["sessions"] = (db, ending) =>
                new UserSessionRepository(db).TerminateWithBrowsersAsync(Owner, ending, CancellationToken.None),
            ["sessions and tokens"] = (db, ending) =>
                new RefreshTokenRepository(db).RevokeAllWithBrowsersAsync(Owner, ending.ExceptIdpSession, null, "r", CancellationToken.None),
        };

    public static TheoryData<string> EveryEnding => [.. Endings.Keys];

    /// <summary>T7: the sessions could not be ended, so the old password stays and nothing else changed either.</summary>
    [Theory]
    [MemberData(nameof(EveryAct))]
    public async Task WhenTheSessionsCannotBeEnded_ThePasswordStays_AndNothingElseChanged(string act)
    {
        var db = Database(throwOn: command => OfSessions(command) ? new TimeoutException() : null);

        await FluentActions.Awaiting(() => Acts[act](Users(db), new SessionEnding(Kept, "r"))).Should().ThrowAsync<TimeoutException>();

        OfSessions(db.Commands[^1]).Should().BeTrue("the act stopped there");
        db.Commands.Should().NotContain(command => command.CommandText.Contains("UPDATE [dbo].[Users]", StringComparison.Ordinal),
            "the password is written after the sessions end");
        db.Commands.Should().OnlyContain(command => command.InTransaction, "the spent link and the ended steps go back with the rest");
        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeFalse();
    }

    /// <summary>T7: and the other way round, a password that could not be written ends no session.</summary>
    [Theory]
    [MemberData(nameof(EveryAct))]
    public async Task WhenThePasswordCannotBeWritten_NoSessionEnds(string act)
    {
        var db = Database(throwOn: command =>
            command.CommandText.Contains("UPDATE [dbo].[Users]", StringComparison.Ordinal) ? new TimeoutException() : null);

        await FluentActions.Awaiting(() => Acts[act](Users(db), new SessionEnding(Kept, "r"))).Should().ThrowAsync<TimeoutException>();

        db.Commands.Should().Contain(command => OfSessions(command));
        db.Commands.Should().OnlyContain(command => command.InTransaction);
        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeFalse();
    }

    /// <summary>T12: nor is anything of the act kept when the browsers could not be ended.</summary>
    [Theory]
    [MemberData(nameof(EveryEnding))]
    public async Task WhenTheBrowsersCannotBeEnded_NothingChanged(string act)
    {
        var db = Database(throwOn: command => OfBrowsers(command) ? new TimeoutException() : null);

        await FluentActions.Awaiting(() => Endings[act](db, new SessionEnding(Kept, "r"))).Should().ThrowAsync<TimeoutException>();

        OfBrowsers(db.Commands[^1]).Should().BeTrue("the act stopped there");
        db.Commands.Should().OnlyContain(command => command.InTransaction, "the ended sessions go back with the rest");
        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeFalse();
    }

    /// <summary>
    /// T12: the browser the act was asked from keeps its single sign-on, whichever key its fingerprint was stored under;
    /// with none to keep, every one ends.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryEnding))]
    public async Task TheBrowsersEnd_AfterTheSessions_AndOnlyTheExceptedOneStays(string act)
    {
        var spared = FakeCredentialHasher.CandidatesOf(CredentialPurpose.IdpSession, "now", "before");
        var db = Database();
        await Endings[act](db, new SessionEnding(Kept, "r", spared));
        await Endings[act](db, new SessionEnding(Kept, "r"));

        var ending = db.Statements.Where(OfBrowsers).ToList();
        ending.Should().HaveCount(2);
        ending[0].CommandText.Should().Contain("(@HasExcept = 0 OR t.[TokenHash] NOT IN (@ExceptHashes1,@ExceptHashes2))");
        ending[0].Parameters["HasExcept"].Should().Be(1);
        ending[0].Parameters["ExceptHashes1"].Should().Be("now");
        ending[0].Parameters["ExceptHashes2"].Should().Be("before");
        ending[1].Parameters["HasExcept"].Should().Be(0);
        ending.Should().OnlyContain(command => command.InTransaction && Equals(command.Parameters["UserId"], Owner));

        var order = db.Statements.TakeWhile(command => !ReferenceEquals(command, ending[1])).ToList();
        order.FindIndex(OfSessionRows).Should().BeInRange(0, order.FindIndex(OfBrowsers) - 1);
        db.Transactions.Should().HaveCount(2).And.OnlyContain(transaction => transaction.Committed);
    }

    [Theory]
    [MemberData(nameof(EveryAct))]
    public async Task TheSessionsItEnded_AreItsAnswer(string act)
    {
        var ended = Guid.NewGuid();
        var db = Database(session: new { Id = ended, UserId = Owner });

        var result = await Acts[act](Users(db), new SessionEnding(Kept, "Password changed"));

        result.Value.Should().ContainSingle().Which.Id.Should().Be(ended);
        var ending = db.Statements.Single(OfSessions);
        ending.CommandText.Should().Contain("t.[Id] <> @ExceptSessionId", "the session it was asked from stays");
        ending.Parameters["ExceptSessionId"].Should().Be(Kept);
        ending.Parameters["UserId"].Should().Be(Owner);
        ending.Parameters["Reason"].Should().Be("Password changed");
        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(EveryAct))]
    public async Task WithNoSessionToKeep_EveryOneEnds(string act)
    {
        var db = Database();

        await Acts[act](Users(db), new SessionEnding(null, "r"));

        db.Statements.Single(OfSessions).CommandText.Should().NotContain("@ExceptSessionId");
    }

    /// <summary>
    /// A person who asked to stay signed in everywhere: no session ends, and the password is written all the same. A change
    /// then leaves their browsers too; a reset takes the account back, so it ends every browser's single sign-on, and first
    /// the one kind of session that none of those would end: a phone app's (ADR 0010).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhenTheSessionsAreToStay_NoneEnds_ButAPhoneAppsAtAReset(bool changed)
    {
        var db = Database();

        var result = changed
            ? await Users(db).ChangePasswordAsync(Account(Owner, ChangedAt), "new-hash", ending: null, CancellationToken.None)
            : await Users(db).ResetPasswordAsync(Owner, Guid.NewGuid(), "new-hash", ending: null, CancellationToken.None);

        result.Value.Should().BeEmpty();
        var ended = db.Statements.Where(OfSessions).ToList();
        ended.Should().HaveCount(changed ? 0 : 1);
        ended.Should().OnlyContain(command =>
            command.CommandText == UserSessionRepository.EndTiedToNoBrowserSql && Equals(command.Parameters["UserId"], Owner));
        db.Statements.Count(OfBrowsers).Should().Be(changed ? 0 : 1);
        db.Statements.Where(command => OfSessions(command) || OfBrowsers(command)).Select(OfSessions).Should().BeInDescendingOrder(
            "the rows go in the one order every act keeps, the sessions before the browsers");
        db.Statements.Where(OfBrowsers).Should().OnlyContain(command => Equals(command.Parameters["HasExcept"], 0));
        db.Statements[^1].CommandText.Should().Be(UserRepository.UpdatePasswordSql);
        db.Transactions.Single().Committed.Should().BeTrue();
    }

    /// <summary>
    /// T9: the account's password is not the one the change was asked over: another change, a reset or a removal came
    /// first. The time decides, to its last digit, and it is compared here: it never travels as a parameter.
    /// </summary>
    [Theory]
    [InlineData(1L)]
    [InlineData(-1L)]
    [InlineData(null)]
    public async Task AChangeOverAReplacedPassword_IsRefused_AndWritesNothing(long? ticksApart)
    {
        var db = Database(passwordChangedAt: ticksApart is { } ticks ? ChangedAt.AddTicks(ticks) : null);

        var result = await Users(db).ChangePasswordAsync(
            Account(Owner, ChangedAt), "new-hash", new SessionEnding(null, "r"), CancellationToken.None);

        result.FirstError.Code.Should().Be(UserErrors.InvalidCurrentPassword.Code);
        db.Statements.Should().ContainSingle().Which.CommandText.Should().Be(AccountLook.Sql);
        db.Statements[0].Parameters.Keys.Should().Equal(["UserId"]);
        db.Transactions.Should().ContainSingle().Which.RolledBack.Should().BeTrue();
        db.Transactions[0].Committed.Should().BeFalse();
    }

    [Fact]
    public async Task AChangeOfAnAccountThatIsGone_IsRefused_AndWritesNothing()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var result = await Users(db).ChangePasswordAsync(
            Account(Owner, null), "new-hash", new SessionEnding(null, "r"), CancellationToken.None);

        result.FirstError.Code.Should().Be(UserErrors.InvalidCurrentPassword.Code);
        db.Statements.Should().ContainSingle();
    }

    /// <summary>
    /// T5: a second step opened with the password this act replaces ends with it, so a step still open says the password
    /// is the one it was opened with, whatever any clock says. A reset ends the steps of every purpose, as before.
    /// </summary>
    [Theory]
    [InlineData("change", true)]
    [InlineData("removal", true)]
    [InlineData("reset", false)]
    public async Task TheOpenSecondSteps_EndWithThePassword(string act, bool signInsAlone)
    {
        var db = Database();

        await Acts[act](Users(db), new SessionEnding(null, "r"));

        var steps = db.Statements.Single(command => command.CommandText.Contains("[TwoFactorChallenges]", StringComparison.Ordinal));
        steps.CommandText.Should().Be(signInsAlone
            ? TwoFactorChallengeRepository.EndOpenSignInStepsSql
            : TwoFactorChallengeRepository.InvalidateEveryPurposeSql);
        steps.Parameters["UserId"].Should().Be(Owner);
        if (signInsAlone)
        {
            steps.Parameters["Purpose"].Should().Be((byte)TwoFactorChallengePurpose.SignIn);
        }
    }

    /// <summary>The outgoing password is read from the account's own row, before the statement that replaces it.</summary>
    [Theory]
    [MemberData(nameof(EveryAct))]
    public async Task TheOutgoingPassword_JoinsItsHistory_BeforeItIsReplaced(string act)
    {
        var db = Database();

        await Acts[act](Users(db), new SessionEnding(null, "r"));

        db.Statements[^2].CommandText.Should().Be(PasswordHistoryRepository.AddOutgoingSql)
            .And.Contain("[PasswordHash] IS NOT NULL", "an account that never had a password adds nothing");
        db.Statements[^2].Parameters["UserId"].Should().Be(Owner);
        db.Statements[^1].CommandText.Should().Contain("[LastPasswordChangeUtc] = GETUTCDATE()",
            "the time a sign-in in flight compares moves with every replacement");
    }

    internal static User Account(Guid id, DateTime? passwordChangedAt = null) =>
        TestHelpers.CreateUser(id: id, passwordChangedAt: passwordChangedAt, passwordEverChanged: passwordChangedAt is not null);

    internal static UserRepository Users(IDbConnectionFactory db) => new(
        db,
        TestHelpers.CreateOptions(new PasswordSettings()),
        Mock.Of<IIdentifierHasher>(),
        TestHelpers.CreateOptions(new AccountDeletionSettings()),
        Mock.Of<IPerUserCryptoService>(),
        Mock.Of<IOtpHasher>());

    private static bool OfSessions(RecordedCommand command) =>
        command.CommandText.Contains("[UserSessions]", StringComparison.Ordinal);

    private static bool OfBrowsers(RecordedCommand command) =>
        command.CommandText.Contains("[IdpSessions]", StringComparison.Ordinal);

    private static bool OfSessionRows(RecordedCommand command) => OfSessions(command) || OfTheProcedure(command);

    private static bool OfTheProcedure(RecordedCommand command) =>
        command.CommandText.Contains("[sp_RevokeAllUserTokens]", StringComparison.Ordinal);

    private static RecordingDbConnectionFactory Database(
        Func<RecordedCommand, Exception?>? throwOn = null, object? session = null) =>
        Database(ChangedAt, throwOn, session);

    private static RecordingDbConnectionFactory Database(
        DateTime? passwordChangedAt, Func<RecordedCommand, Exception?>? throwOn = null, object? session = null) => new(
        affectedRows: 1,
        rowFor: command => OfSessions(command) ? session
            : OfTheProcedure(command) ? new { RevokedTokenCount = 1 }
            : AccountLookDoubles.Row(command, passwordChangedAt),
        throwOn: throwOn);
}
