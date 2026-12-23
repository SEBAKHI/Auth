using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;
using ErrorOr;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// OI-114, E2 and E4: a sign-in writes its session and first token together, or opens its second step, only after one
/// more look at the account under the owner's lock. What the look refuses: <c>SignInPremiseTests</c>.
/// </summary>
/// <remarks>
/// Deliberate breaks, each verified red: the look taken out of the birth, or out of the opening of the step; the look
/// made before the lock; the session and the token written in two transactions.
/// </remarks>
public sealed class SignInBirthSqlTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly DateTime ChangedAt = new DateTime(2026, 11, 3, 9, 15, 27, DateTimeKind.Utc).AddTicks(1234567);

    private static Task<ErrorOr<Success>> WriteAsync(RecordingDbConnectionFactory db, bool birth, bool passwordProven)
    {
        var premise = SignInPremise.Of(passwordProven, ChangedAt);
        return birth
            ? new UserSessionRepository(db).CreateWithFirstTokenAsync(
                TestHelpers.CreateUserSession(userId: Owner), TestHelpers.CreateRefreshToken(userId: Owner), premise, CancellationToken.None)
            : new TwoFactorChallengeRepository(db).OpenSignInStepAsync(
                TwoFactorChallenge.Create(Owner, "hash", null), premise, CancellationToken.None);
    }

    public static TheoryData<bool, string> EveryRefusal()
    {
        var rows = new TheoryData<bool, string>();
        foreach (var birth in new[] { true, false })
        {
            foreach (var change in new[] { "password replaced", "password removed", "account gone", "account inactive", "locked by an administrator" })
            {
                rows.Add(birth, change);
            }
        }

        return rows;
    }

    /// <summary>T5: what changed between the proof and the write refuses both, and neither writes anything.</summary>
    [Theory]
    [MemberData(nameof(EveryRefusal))]
    public async Task AnAccountThatChangedSinceTheProof_GetsNothing(bool birth, string change)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, rowFor: command => change switch
        {
            "password replaced" => AccountLookDoubles.Row(command, ChangedAt.AddTicks(1)),
            "password removed" => AccountLookDoubles.Row(command, ChangedAt.AddDays(1)),
            "account inactive" => AccountLookDoubles.Row(command, ChangedAt, UserStatus.Inactive),
            "locked by an administrator" => AccountLookDoubles.Row(command, ChangedAt, UserStatus.Locked),
            _ => null,
        });

        var result = await WriteAsync(db, birth, passwordProven: true);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(change switch
        {
            "account inactive" => UserErrors.AccountInactive.Code,
            "locked by an administrator" => UserErrors.AccountLocked.Code,
            _ => UserErrors.InvalidCredentials.Code,
        });
        db.Commands.Select(command => command.CommandText).Should().Equal([NamedLock.Sql, AccountLook.Sql],
            "the look comes after the lock, and nothing after a refusal");
        db.Transactions.Should().ContainSingle().Which.RolledBack.Should().BeTrue();
        db.Transactions[0].Committed.Should().BeFalse();
    }

    /// <summary>
    /// T5: only who proved the password is asked about it; a provider, an emailed code or a passkey goes on. The same
    /// password hashed again changes its hash alone, which the look does not read.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AnAccountThatDidNotChange_OrThatProvedNoPassword_IsWritten(bool birth, bool passwordProven)
    {
        var now = passwordProven ? ChangedAt : ChangedAt.AddDays(1);
        var db = new RecordingDbConnectionFactory(affectedRows: 1, rowFor: command => AccountLookDoubles.Row(command, now));

        var result = await WriteAsync(db, birth, passwordProven);

        result.IsError.Should().BeFalse();
        AccountLook.Sql.Should().NotContain("PasswordHash");
        db.Statements.Should().HaveCount(3);
        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeTrue();
    }

    /// <summary>T3: the session's row or its token could not be written: neither is left.</summary>
    [Theory]
    [InlineData("INSERT INTO [dbo].[UserSessions]")]
    [InlineData("sp_CreateRefreshToken")]
    public async Task ASessionAndItsFirstToken_AreWrittenTogether_OrNotAtAll(string failing)
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => AccountLookDoubles.Row(command, ChangedAt),
            throwOn: command => command.CommandText.Contains(failing, StringComparison.Ordinal) ? new TimeoutException() : null);

        await FluentActions.Awaiting(() => WriteAsync(db, birth: true, passwordProven: true)).Should().ThrowAsync<TimeoutException>();

        db.Commands[^1].CommandText.Should().Contain(failing);
        db.Commands.Should().OnlyContain(command => command.InTransaction);
        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeFalse();
    }
}
