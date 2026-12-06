using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// X12, LK5 and owner decision G8: a completed sign-in lifts an automatic lock and
/// starts a new count only when it proved the password; any other sign-in writes
/// the last-login fields and nothing else. A completed reset or change shares the
/// one clearing clause. None of them touches a live administrator's lock.
/// </summary>
/// <remarks>
/// <para>
/// ARR-0638, migration step (iv): an administrator's lock written before Lock()
/// zeroed the count (7c6a0c52) can hold a count above zero, and would read as
/// automatic. The owner zeroes those before the deploy ([X12-O1]); after that the
/// clause below leaves every administrator's row alone, because it lifts only a
/// row with a count above zero or an expiry already passed. Held here on the text,
/// and on SQL Server by the probe.
/// </para>
/// <para>
/// Deliberate break (G8): ignore <c>passwordProven</c> and always send the clearing
/// statement. The false-branch assertions turn red.
/// </para>
/// </remarks>
public class SuccessRepairSqlTests
{
    private const string ClearsAutomaticOrLapsed =
        "Status = 3 AND (FailedLoginAttempts > 0 OR LockoutEndUtc <= SYSUTCDATETIME())";

    [Fact]
    public async Task PasswordProvingSignIn_LiftsTheAutomaticLock_AndStartsANewCount()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, rowFor: _ => null);

        await LockSql.Repository(db).RecordSuccessfulLoginAsync(Guid.NewGuid(), "203.0.113.5", passwordProven: true, CancellationToken.None);

        var sql = LockSql.Normalize(db.LastCommand!.CommandText);
        sql.Should().Contain($"Status = CASE WHEN {ClearsAutomaticOrLapsed} THEN 1 ELSE Status END");
        sql.Should().Contain($"LockoutEndUtc = CASE WHEN {ClearsAutomaticOrLapsed} THEN NULL ELSE LockoutEndUtc END");
        sql.Should().Contain("FailedLoginAttempts = 0");
        sql.Should().Contain("LastLoginUtc = SYSUTCDATETIME(), LastLoginIp = @IpAddress");
    }

    [Fact]
    public async Task OtherSignIn_WritesTheLastLoginFieldsAndNothingElse()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, rowFor: _ => null);

        await LockSql.Repository(db).RecordSuccessfulLoginAsync(Guid.NewGuid(), "203.0.113.5", passwordProven: false, CancellationToken.None);

        var sql = LockSql.Normalize(db.LastCommand!.CommandText);
        var set = sql[..sql.IndexOf(" OUTPUT ", StringComparison.Ordinal)];
        set.Should().Be("UPDATE dbo.Users SET LastLoginUtc = SYSUTCDATETIME(), LastLoginIp = @IpAddress, ModifiedAt = SYSUTCDATETIME()");
        set.Should().NotContain("Status").And.NotContain("FailedLoginAttempts").And.NotContain("LockoutEndUtc");
    }

    [Fact]
    public async Task ClearAutomaticLock_SharesTheClause_SparesDeletedRows_AndTheSecondFactor()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, rowFor: _ => null);

        await LockSql.Repository(db).ClearAutomaticLockAsync(Guid.NewGuid(), CancellationToken.None);

        var sql = LockSql.Normalize(db.LastCommand!.CommandText);
        sql.Should().Contain(LockSql.Normalize(UserRepositoryClause()));
        sql.Should().EndWith("WHERE Id = @UserId AND IsDeleted = 0");
        sql.Should().NotContain("TwoFactorAuth", "a password reset never clears the second factor's counter");
    }

    [Fact]
    public void Clause_LeavesALiveAdministratorsLock_AfterMigrationStepFour()
    {
        // The administrator's lock is count 0 with no expiry or one ahead: neither
        // "count above zero" nor "expiry passed" matches it, so its status and its
        // expiry stay; the count it already holds (0) is written again.
        var clause = LockSql.Normalize(UserRepositoryClause());

        clause.Should().Contain($"WHEN {ClearsAutomaticOrLapsed} THEN 1 ELSE Status END");
        clause.Should().NotContain("FailedLoginAttempts >= ", "the old rule read a count at the threshold as automatic");
        clause.Should().NotContain("LockoutEndUtc IS NULL", "a missing expiry alone never marks a lock as automatic or administrative");
    }

    [Fact]
    public async Task SignIn_ReportsTheLockItLifted()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: _ => LockSql.Row((int)UserStatus.Locked, 100, null, (int)UserStatus.Active, 0, null));

        var recorded = await LockSql.Repository(db).RecordSuccessfulLoginAsync(
            Guid.NewGuid(), null, passwordProven: true, CancellationToken.None);

        recorded!.Transition.LiftedAutomaticLock(DateTime.UtcNow).Should().BeTrue();
    }

    /// <summary>
    /// S25 PR A (AD10, IN 2): the two sign-in statements report the last sign-in they
    /// replaced, read from <c>deleted</c> (the row before the statement); the other lock
    /// statements do not read it. Deliberate break: read <c>inserted.</c>; red, and
    /// every account would then look as if it had signed in a moment ago.
    /// </summary>
    [Fact]
    public void TheSignInStatements_ReportThePreviousSignIn_FromTheRowBeforeTheStatement()
    {
        foreach (var sql in new[] { UserRepository.RecordSuccessfulPasswordLoginSql, UserRepository.RecordSuccessfulLoginSql })
        {
            var text = LockSql.Normalize(sql);
            text.Should().Contain("inserted.LockoutEndUtc AS AfterLockoutEndUtc, deleted.LastLoginUtc AS PriorLastLoginUtc WHERE Id = @UserId");
            text.Should().NotContain("inserted.LastLoginUtc");
        }

        foreach (var sql in new[] { UserRepository.RecordFailedLoginSql, UserRepository.ClearAutomaticLockSql, UserRepository.RepairLapsedLockSql })
        {
            LockSql.Normalize(sql).Should().NotContain("LastLoginUtc", "only a sign-in has a reason to read it");
        }
    }

    [Fact]
    public async Task SignIn_ReadsThePreviousSignIn_AsUtc()
    {
        var previous = new DateTime(2026, 11, 2, 8, 30, 15, 123, DateTimeKind.Unspecified).AddTicks(4567);
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: _ => SignInRow(previous));

        var recorded = await LockSql.Repository(db).RecordSuccessfulLoginAsync(
            Guid.NewGuid(), "203.0.113.5", passwordProven: false, CancellationToken.None);

        recorded!.PriorLastLoginUtc.Should().Be(previous, "DATETIME2 keeps every tick; nothing is rounded on the way back");
        recorded.PriorLastLoginUtc!.Value.Kind.Should().Be(DateTimeKind.Utc);
        recorded.Prior.HasSignedInBefore.Should().BeTrue();
        recorded.Transition.LiftedAutomaticLock(DateTime.UtcNow).Should().BeFalse("the lock columns are reported as before");
    }

    [Fact]
    public async Task SignIn_OfAnAccountThatNeverSignedIn_ReadsNever()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, rowFor: _ => SignInRow(null));

        var recorded = await LockSql.Repository(db).RecordSuccessfulLoginAsync(
            Guid.NewGuid(), null, passwordProven: true, CancellationToken.None);

        recorded!.Prior.Should().Be(PriorSignIn.Never);
        recorded.Prior.HasSignedInBefore.Should().BeFalse();
    }

    /// <summary>
    /// S25 PR A: the full-row update never writes the last-login fields. A copy loaded
    /// before an account's first sign-in and saved after it would write NULL back, and
    /// the next new device would pass as the account's first. Deliberate break: put
    /// <c>[LastLoginUtc] = @LastLoginUtc</c> back; red.
    /// </summary>
    [Fact]
    public void TheFullRowUpdate_LeavesTheLastLoginFieldsToTheSignInStatements()
    {
        var source = File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth.Infrastructure", "Persistence", "UserRepository.cs"));
        var start = source.IndexOf("public async Task UpdateAsync(User user", StringComparison.Ordinal);
        start.Should().BePositive();
        var body = source[start..source.IndexOf("public async Task DeleteAsync(", start, StringComparison.Ordinal)];

        body.Should().Contain("UPDATE [dbo].[Users] SET", "the right method was cut");
        body.Should().NotContain("[LastLoginUtc] =");
        body.Should().NotContain("[LastLoginIp] =");
    }

    private static object SignInRow(DateTime? priorLastLoginUtc) => new
    {
        BeforeStatus = (int)UserStatus.Active,
        BeforeFailedAttempts = 0,
        BeforeLockoutEndUtc = (DateTime?)null,
        AfterStatus = (int)UserStatus.Active,
        AfterFailedAttempts = 0,
        AfterLockoutEndUtc = (DateTime?)null,
        PriorLastLoginUtc = priorLastLoginUtc,
    };

    /// <summary>The shared clause, as the repository declares it.</summary>
    private static string UserRepositoryClause()
    {
        var field = typeof(UserRepository).GetField(
            "AutomaticLockClearSetClause",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        field.Should().NotBeNull("the clearing clause is declared once (DRY)");
        return (string)field!.GetRawConstantValue()!;
    }
}
