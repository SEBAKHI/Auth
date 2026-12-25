using System.Text.RegularExpressions;
using Auth.Domain.Entities;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// Guards the SQL behind "one row per sign-in ceremony".
///
/// The three states a login attempt can be in are encoded in columns rather than
/// in a status column: a ceremony still waiting on its second factor is the
/// otherwise-unreachable combination of IsSuccessful = 0 with no FailureReason.
/// That encoding is only worth anything if every reader honours it, and the
/// readers are raw Dapper SQL that no handler test can see. So the SQL text is
/// the unit under test, the same approach SessionPersistenceSqlTests takes.
///
/// The specific regression this exists for: counting an unfinished ceremony as a
/// failed sign-in, which is what painted every clean two-factor login red.
/// </summary>
public class LoginAttemptPersistenceSqlTests
{
    [Fact]
    public void TheInsertCarriesTheCeremonyLink()
    {
        // Without the column on the way in there is nothing to settle later, and
        // the verify step would silently fall back to leaving a second row.
        var repository = ReadLoginAttemptRepository();

        repository.Should().Contain("[TwoFactorChallengeId]");
        repository.Should().Contain("@TwoFactorChallengeId");
        repository.Should().Contain("attempt.TwoFactorChallengeId");
    }

    [Fact]
    public async Task TheResolveUpdateTouchesOnlyAnOpenCeremony()
    {
        // This predicate is the whole concurrency and idempotency story. Without
        // it a retry, a duplicate verify, or a late session-limit refusal would
        // overwrite an outcome that was already recorded.
        var db = new RecordingDbConnectionFactory(affectedRows: 1, scalarFor: _ => Guid.NewGuid());
        await new LoginAttemptRepository(db).ResolveTwoFactorCeremonyAsync(
            Guid.NewGuid(), true, null, "198.51.100.7", "Firefox/121.0", CancellationToken.None);

        var resolve = LockSql.Normalize(db.Commands.Should().ContainSingle().Subject.CommandText);
        resolve.Should().StartWith("UPDATE dbo.LoginAttempts SET");
        resolve.Should().EndWith("WHERE TwoFactorChallengeId = @ChallengeId AND IsSuccessful = 0 AND FailureReason IS NULL");
    }

    /// <summary>
    /// S25 PR B (AD6): the settlement returns the row it settled, so the sign-in it
    /// completed can leave its own row out of the history it is compared with; no row
    /// back (nothing open) is null, never an empty id. Deliberate break: drop the
    /// <c>OUTPUT</c> clause; red.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSettlementReturnsTheSettledRowsId_OrNullWhenNothingWasOpen(bool rowWasOpen)
    {
        var settledId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 0, scalarFor: _ => rowWasOpen ? settledId : null);

        var returned = await new LoginAttemptRepository(db).ResolveTwoFactorCeremonyAsync(
            Guid.NewGuid(), true, null, "198.51.100.7", "Firefox/121.0", CancellationToken.None);

        var sql = LockSql.Normalize(db.Commands.Should().ContainSingle().Subject.CommandText);
        sql.Should().Contain("OUTPUT inserted.Id WHERE TwoFactorChallengeId = @ChallengeId",
            "the id comes from the row the statement itself settled");
        returned.Should().Be(rowWasOpen ? settledId : null);
    }

    /// <summary>
    /// S25 PR A (AD6): a successful settlement describes the request that completed
    /// the ceremony; a refused one completed nothing and keeps the password step's
    /// address and agent, where the password was proven (the failing-address feed
    /// counts such rows). The open-row predicate is unchanged. Deliberate break: make
    /// either assignment unconditional again; the refusal case is red.
    /// </summary>
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "Too many incorrect verification codes")]
    public async Task TheSettlementWritesTheSettlingRequestsAddressAndAgent_OnlyOnASuccess(bool succeeded, string? reason)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, scalarFor: _ => Guid.NewGuid());
        var challengeId = Guid.NewGuid();

        await new LoginAttemptRepository(db).ResolveTwoFactorCeremonyAsync(
            challengeId, succeeded, reason, "198.51.100.7", "Firefox/121.0", CancellationToken.None);

        var command = db.Commands.Should().ContainSingle().Subject;
        var sql = LockSql.Normalize(command.CommandText);
        sql.Should().Contain(
            "IpAddress = CASE WHEN @Succeeded = 1 THEN COALESCE(LEFT(@IpAddress, 45), IpAddress) ELSE IpAddress END",
            "a refusal keeps the opening address, a missing address keeps it too, and a longer header cannot fail the statement");
        sql.Should().Contain(
            "UserAgent = CASE WHEN @Succeeded = 1 THEN COALESCE(LEFT(@UserAgent, 500), UserAgent) ELSE UserAgent END",
            "a refusal keeps the opening agent, and an absent header never erases it");
        sql.Should().NotContainAny(
            new[] { "IpAddress = COALESCE(", "UserAgent = COALESCE(" },
            "no assignment may move the address or agent whatever the outcome");
        sql.Should().EndWith(
            "WHERE TwoFactorChallengeId = @ChallengeId AND IsSuccessful = 0 AND FailureReason IS NULL",
            "a settled row is still refused: the open-row predicate is exactly as it was");
        command.Parameters["Succeeded"].Should().Be(succeeded,
            "the outcome the CASE reads is the one the caller settled");
        command.Parameters["IpAddress"].Should().Be("198.51.100.7");
        command.Parameters["UserAgent"].Should().Be("Firefox/121.0");
        command.Parameters["ChallengeId"].Should().Be(challengeId);
        command.Parameters["FailureReason"].Should().Be(reason);
    }

    /// <summary>
    /// OI-318: the end of a sign-in held for a new password is the ceremony's settlement, on the row with its
    /// id and only while that row still waits for the password: one already settled is not touched again.
    /// Deliberate break: drop the reason from the predicate; red.
    /// </summary>
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "Maximum concurrent sessions reached")]
    public async Task AHeldSignInsSettlement_IsTheCeremonys_OnARowThatStillWaitsForThePassword(bool succeeded, string? reason)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, scalarFor: _ => Guid.NewGuid());
        var repository = new LoginAttemptRepository(db);
        var attemptId = Guid.NewGuid();

        await repository.ResolveTwoFactorCeremonyAsync(
            Guid.NewGuid(), succeeded, reason, "2001:db8:1:2::9", "Firefox/121.0", CancellationToken.None);
        await repository.SettleHeldSignInAsync(
            attemptId, succeeded, reason, "2001:db8:1:2::9", "Firefox/121.0", CancellationToken.None);

        static string[] Parts(string sql) => LockSql.Normalize(sql).Split(" WHERE ");
        db.Commands.Should().HaveCount(2);
        var ceremony = db.Commands[0];
        var held = db.Commands[1];
        Parts(held.CommandText)[0].Should().Be(Parts(ceremony.CommandText)[0], "both write the same outcome");
        Parts(held.CommandText)[1].Should().Be("Id = @AttemptId AND IsSuccessful = 0 AND FailureReason = @Waiting");
        held.Parameters["AttemptId"].Should().Be(attemptId);
        held.Parameters["Waiting"].Should().Be("Password change required");
        foreach (var written in new[] { "Succeeded", "FailureReason", "IpAddress", "UserAgent", "SourceKey", "SourceWideKey" })
        {
            held.Parameters[written].Should().Be(ceremony.Parameters[written], written);
        }
    }

    /// <summary>
    /// The address and agent reach the insert as the client sent them, into columns of
    /// 45 and 500 characters. Uncut, a 600-character user agent turned a refused password
    /// into a 500 with no row (so the per-source count never saw it) and a completed
    /// sign-in into a failure after its session was written. Deliberate break: drop either
    /// <c>LEFT</c>; red.
    /// </summary>
    [Fact]
    public async Task TheInsertCutsTheAddressAndAgentToTheirColumns()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var longAgent = new string('x', 600);
        var attempt = LoginAttempt.CreateFailure(
            "user@example.com", "Invalid password", "198.51.100.7", longAgent, userId: Guid.NewGuid());

        await new LoginAttemptRepository(db).CreateAsync(attempt, CancellationToken.None);

        var command = db.Commands.Should().ContainSingle().Subject;
        var sql = LockSql.Normalize(command.CommandText);
        sql.Should().Contain("LEFT(@IpAddress, 45), LEFT(@UserAgent, 500)",
            "both header values are cut to their columns before they are written");
        command.Parameters["UserAgent"].Should().Be(longAgent,
            "the cut is the statement's: the caller's value is passed as it came");
    }

    /// <summary>
    /// OI-326 PR E (T-E4), pinned whole (review of #233, R2-6): each column of the insert takes its own value,
    /// the source's two keys among them, from the address the row records. Deliberate break: swap the two keys'
    /// values; red.
    /// </summary>
    [Fact]
    public async Task TheInsertWritesEachColumnItsValue_TheSourceKeysFromItsAddress()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var attempt = LoginAttempt.CreateFailure(
            "user@example.com", "Invalid password", "2001:db8:1:2::9", "agent", userId: Guid.NewGuid());

        await new LoginAttemptRepository(db).CreateAsync(attempt, CancellationToken.None);

        var command = db.Commands.Should().ContainSingle().Subject;
        LockSql.Normalize(command.CommandText).Should().Be(
            "INSERT INTO dbo.LoginAttempts ( Id, UserId, Username, IsSuccessful, FailureReason, " +
            "IpAddress, UserAgent, AttemptedAt, ApplicationId, TwoFactorChallengeId, SourceKey, SourceWideKey ) " +
            "VALUES ( @Id, @UserId, @Username, @IsSuccessful, @FailureReason, " +
            "LEFT(@IpAddress, 45), LEFT(@UserAgent, 500), @AttemptedAt, @ApplicationId, @TwoFactorChallengeId, @SourceKey, @SourceWideKey )");
        command.Parameters["SourceKey"].Should().Be("2001:db8:1:2::/64", "the network the address is in");
        command.Parameters["SourceWideKey"].Should().Be("2001:db8:1::/48", "and its /48");
    }

    /// <summary>
    /// S25 PR A (AD15): four queries with no production caller are gone. Deliberate
    /// break: restore one of them; red.
    /// </summary>
    [Fact]
    public void TheFourDeadQueriesAreGone()
    {
        var repository = ReadLoginAttemptRepository();
        var contract = File.ReadAllText(Path.Combine(
            SolutionDirectory(), "Auth.Domain", "Interfaces", "Repositories", "ILoginAttemptRepository.cs"));

        foreach (var name in new[] { "GetRecentByEmailAsync", "GetRecentByIpAsync", "CountFailedAttemptsAsync", "CountFailedAttemptsByIpAsync" })
        {
            repository.Should().NotContain(name);
            contract.Should().NotContain(name);
        }

        // The live per-source ceiling (X12; per network and per /48 since OI-326 PR E) stays.
        contract.Should().Contain("HasReachedSourceFailureCeilingAsync");
    }

    /// <summary>
    /// D-S25-1 (a), the owner, 2026-12-06: the familiar-source door keeps counting the
    /// code exchange's success rows. Since OI-178 such a row carries the person's
    /// browser address, so a person who works in applications by single sign-on stays
    /// familiar from home. Deliberate break: add <c>[ApplicationId] IS NULL</c> to the
    /// address leg; red.
    /// </summary>
    [Fact]
    public void AnApplicationsSuccessRow_KeepsItsAddressFamiliar()
    {
        var addressLeg = Section(LoginAttemptRepository.FamiliarSourceSql, "SELECT 1 FROM [dbo].[LoginAttempts]", "OR EXISTS");

        addressLeg.Should().Contain("[IsSuccessful] = 1");
        addressLeg.Should().Contain("[SourceKey] = @SourceKey", "the network the address is in (OI-326 PR E)");
        addressLeg.Should().NotContain("ApplicationId", "an exchange row records the browser, not the application server");
    }

    [Fact]
    public void TheHistoryQueryToleratesAMissingChallengeRow()
    {
        // Challenges are purged on a far shorter policy than attempts. An INNER
        // JOIN would quietly drop older sign-ins out of the user's own history.
        var history = MethodBody(
            ReadLoginAttemptRepository(),
            "public async Task<IReadOnlyList<SignInHistoryEntry>> GetSignInHistoryAsync",
            "internal const string SourceFailureCountsSql");

        history.Should().Contain("LEFT JOIN [dbo].[TwoFactorChallenges]");
        history.Should().Contain("ISNULL(ch.[AttemptCount], 0)");
        history.Should().NotContain("INNER JOIN");
    }

    [Fact]
    public void EveryDashboardFailureCountExcludesUnfinishedCeremonies()
    {
        // A failure is a row that failed AND says why. Any bare [IsSuccessful] = 0
        // in the stats query counts ceremonies that are merely waiting, which is
        // the defect: for a tenant on two-factor it inflates every failure number
        // by roughly one per successful sign-in.
        var stats = MethodBody(
            ReadDashboardRepository(),
            "public async Task<AuthStatsSnapshot> GetAuthStatsAsync",
            "private static string ToSqlServerTimeZone");

        var unguarded = Regex.Matches(stats, @"\[IsSuccessful\]\s*=\s*0(?!\s*AND\s+(la\.)?\[FailureReason\] IS NOT NULL)")
            .Select(match => Line(stats, match.Index))
            .Where(line => !line.Contains("TOP (10)", StringComparison.Ordinal))
            .ToList();

        // The top-failing-IP query is the one deliberate exception and is asserted
        // separately below; it is identified by its own predicate, not by position.
        unguarded
            .Where(line => !IsTopFailingIpPredicate(stats, line))
            .Should()
            .BeEmpty("every failure aggregate must require a reason");
    }

    [Fact]
    public void TheTopFailingIpQueryStillCountsUnfinishedCeremonies()
    {
        // Deliberately unlike every other aggregate. This feed drives the only
        // automated attack alert in the product, and an address that produced
        // correct passwords for ten accounts and stopped at the second factor is
        // the strongest signal it carries. Excluding those because they are not
        // technically failures would let an attacker go dark by using credentials
        // that work.
        var stats = MethodBody(
            ReadDashboardRepository(),
            "public async Task<AuthStatsSnapshot> GetAuthStatsAsync",
            "private static string ToSqlServerTimeZone");

        var topIps = Section(stats, "-- Top failing IP addresses", "-- Outcomes per application");

        topIps.Should().Contain("[IsSuccessful] = 0");
        topIps.Should().NotContain("[FailureReason] IS NOT NULL");
    }

    [Fact]
    public void ThePerAddressCeilingCountsOnlyWrongPasswords()
    {
        // Refusals ("Account locked", "Source locked") and open ceremonies are rows
        // too. Counting them would let each refused retry re-arm the window, and a
        // shared address could then be kept refused for ever by one request per
        // window.
        var count = LoginAttemptRepository.SourceFailureCountsSql;
        var bound = MethodBody(
            ReadLoginAttemptRepository(),
            "public async Task<bool> HasReachedSourceFailureCeilingAsync",
            "internal const string FamiliarSourceSql");

        count.Should().Contain("AND [IsSuccessful] = 0");
        count.Should().Contain("AND [FailureReason] = @WrongPassword");
        bound.Should().Contain("LoginFailureReasons.InvalidPassword");
    }

    /// <summary>
    /// OI-326 PR E (T-E1, T-E2), pinned whole (review of #233, R2-6): the network's count carries the alias the
    /// network's ceiling reads, the /48's the /48's, and a row written before the keys counts in both by its
    /// address. Whitespace collapsed only: the transitional read's port class is in brackets. Deliberate break:
    /// swap the two aliases; red.
    /// </summary>
    [Fact]
    public void TheSourceCounts_EachCarryTheirOwnAlias()
    {
        static string Spaced(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

        Spaced(LoginAttemptRepository.SourceFailureCountsSql).Should().Be(Spaced(
            "SELECT COUNT(CASE WHEN [SourceKey] = @SourceKey OR " + LoginAttemptSource.LegacyMatch + " THEN 1 END) AS [Network], " +
            "COUNT(CASE WHEN [SourceWideKey] = @SourceWideKey OR " + LoginAttemptSource.LegacyMatch + " THEN 1 END) AS [WideNetwork] " +
            "FROM [dbo].[LoginAttempts] WHERE [UserId] = @UserId AND [IsSuccessful] = 0 " +
            "AND [FailureReason] = @WrongPassword AND [AttemptedAt] >= @Since"));
    }

    [Fact]
    public void FamiliarityByDeviceRequiresALiveSession()
    {
        // Session rows are kept for history. A device the owner forgot or an
        // administrator revoked must not stay familiar for the life of the table.
        var familiar = LoginAttemptRepository.FamiliarSourceSql;

        familiar.Should().Contain("AND [IsSuccessful] = 1");
        familiar.Should().Contain("AND [EndedAt] IS NULL");
        familiar.Should().Contain("AND [ExpiresAt] > GETUTCDATE()");
    }

    [Fact]
    public void TheReasonConstantsStillSpellTheLiteralsTheReadersMatch()
    {
        // The dashboard matches N'Account locked' as prose; the per-address ceiling
        // matches the constant. Both stay true only while the constants keep the
        // exact text the table comment documents.
        Auth.Domain.Constants.LoginFailureReasons.AccountLocked.Should().Be("Account locked");
        Auth.Domain.Constants.LoginFailureReasons.InvalidPassword.Should().Be("Invalid password");
        Auth.Domain.Constants.LoginFailureReasons.PasswordChangeRequired.Should().Be("Password change required");
    }

    [Fact]
    public void TheLockedOutMetricStillMatchesTheLiteralTheLoginFlowWrites()
    {
        // Coupled to prose by design, and noted in the table comment. If the
        // vocabulary is ever reworked this metric silently reports zero rather
        // than failing, so it is pinned here.
        ReadDashboardRepository().Should().Contain("N'Account locked'");
    }

    private static bool IsTopFailingIpPredicate(string stats, string line)
    {
        var section = Section(stats, "-- Top failing IP addresses", "-- Outcomes per application");
        return section.Contains(line.Trim(), StringComparison.Ordinal);
    }

    private static string Line(string text, int index)
    {
        var start = text.LastIndexOf('\n', index) + 1;
        var end = text.IndexOf('\n', index);
        return end < 0 ? text[start..] : text[start..end];
    }

    private static string Section(string text, string from, string to)
    {
        var start = text.IndexOf(from, StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, $"'{from}' must be present");

        var end = text.IndexOf(to, start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(-1, $"'{to}' must follow '{from}'");

        return text[start..end];
    }

    /// <summary>
    /// S25 PR B (AD6, ARR-0785): the sign-in comparison's batch. Its count reads the index
    /// alone (only <c>UserId</c> and <c>AttemptedAt</c>, the two keys of
    /// <c>IX_LoginAttempts_UserId</c>), and nothing else runs above the threshold. Its two reads
    /// of rows' contents leave this sign-in's own row out, count only platform successes as the
    /// account's history and failures from the floor, and name the refused-password reasons by
    /// the same constants the handlers write. Deliberate break: drop the
    /// <c>[Id] &lt;&gt; @CurrentAttemptId</c> exclusion from the baseline; red.
    /// </summary>
    [Fact]
    public void TheRiskBatch_CountsFromTheIndex_AndLeavesThisSignInsRowOut()
    {
        var sql = LockSql.Normalize(Auth.Infrastructure.Persistence.SignInRiskReadRepository.AttemptEvidenceSql);
        var count = sql[..sql.IndexOf("SELECT @Rows;", StringComparison.Ordinal)];
        var failures = Section(sql, "IF @Rows <= @FloodThreshold BEGIN", "SELECT TOP (200)");
        var baseline = sql[sql.IndexOf("SELECT TOP (200)", StringComparison.Ordinal)..];

        count.Should().Be(
            "DECLARE @Rows INT = ( SELECT COUNT(*) FROM ( SELECT TOP (@CountCap) 1 AS x FROM dbo.LoginAttempts "
            + "WHERE UserId = @UserId AND AttemptedAt >= @Since AND AttemptedAt < @SignInAt) w); ",
            "the count names only the index's two keys, so it never looks a row up");
        sql.Should().Contain("SELECT @Rows; IF @Rows <= @FloodThreshold BEGIN", "above the threshold nothing is searched");

        failures.Should().Contain("AND Id <> @CurrentAttemptId AND AttemptedAt < @SignInAt");
        failures.Should().Contain("AND FailureReason IN (@InvalidPassword, @AccountLocked, @SourceLocked)");
        failures.Should().Contain("SELECT ISNULL(MAX(AttemptedAt), @FailSince) FROM dbo.LoginAttempts WHERE UserId = @UserId "
            + "AND IsSuccessful = 1 AND ApplicationId IS NULL AND Id <> @CurrentAttemptId AND AttemptedAt >= @FailSince "
            + "AND AttemptedAt < @SignInAt)) f;", "the floor is the last platform success before this sign-in, not a concurrent one");
        failures.Should().Contain("SELECT TOP (3)");

        baseline.Should().Contain("SELECT TOP (500) IpAddress, AttemptedAt FROM dbo.LoginAttempts WHERE UserId = @UserId "
            + "AND IsSuccessful = 1 AND ApplicationId IS NULL AND Id <> @CurrentAttemptId "
            + "AND AttemptedAt >= @Since AND AttemptedAt < @SignInAt ORDER BY AttemptedAt DESC");
        baseline.Should().Contain("GROUP BY r.IpAddress ORDER BY MAX(r.AttemptedAt) DESC");
    }

    /// <summary>
    /// S25 PR B (ARR-0786): the dormancy read leaves this sign-in's own session out, or a
    /// sign-in would always find itself active and no account would ever be dormant; it reads
    /// live sessions only, the filter of <c>IX_UserSessions_UserId</c>. Deliberate break: drop
    /// the exclusion; red.
    /// </summary>
    [Fact]
    public void TheDormancyRead_LeavesThisSignInsOwnSessionOut()
    {
        LockSql.Normalize(Auth.Infrastructure.Persistence.SignInRiskReadRepository.OtherSessionActivitySql).Should().Be(
            "SELECT MAX(LastActivityAt) FROM dbo.UserSessions WHERE UserId = @UserId AND EndedAt IS NULL AND Id <> @ExcludedSessionId;");
    }

    /// <summary>
    /// S25 PR B (AD10, ARR-0785): the batch binds the three failure reasons from the constants
    /// the handlers write, sends its times as DATETIME2, takes the caller's deadline and sets no
    /// command timeout of its own; above the threshold it reads nothing else.
    /// </summary>
    [Theory]
    [InlineData(5, false)]
    [InlineData(301, true)]
    public async Task TheRiskBatch_BindsTheConstantsAndTheDeadline_AndStopsAboveTheThreshold(int rows, bool flooded)
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 0,
            rowFor: _ => flooded
                ? new ResultSets(new { Rows = rows })
                : new ResultSets(new { Rows = rows }, new { Failures = 2 }, new { IpAddress = "198.51.100.7" }));
        var signInAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var query = new Auth.Domain.ReadModels.Authentication.SignInAttemptQuery(
            Guid.NewGuid(), Guid.NewGuid(), signInAt, signInAt.AddDays(-90), signInAt.AddHours(-1), FloodThreshold: 300);

        var evidence = await new Auth.Infrastructure.Persistence.SignInRiskReadRepository(db)
            .GetAttemptEvidenceAsync(query, CancellationToken.None);

        evidence.Flooded.Should().Be(flooded);
        evidence.RowsInWindow.Should().Be(rows);
        if (flooded)
        {
            evidence.FailuresAfterFloor.Should().Be(0);
            evidence.BaselineAddresses.Should().BeEmpty();
        }
        else
        {
            evidence.FailuresAfterFloor.Should().Be(2);
            evidence.BaselineAddresses.Should().Equal("198.51.100.7");
        }

        var command = db.Commands.Should().ContainSingle("one round trip").Subject;
        command.Parameters["InvalidPassword"].Should().Be(Auth.Domain.Constants.LoginFailureReasons.InvalidPassword);
        command.Parameters["AccountLocked"].Should().Be(Auth.Domain.Constants.LoginFailureReasons.AccountLocked);
        command.Parameters["SourceLocked"].Should().Be(Auth.Domain.Constants.LoginFailureReasons.SourceLocked);
        command.Parameters["CountCap"].Should().Be(301);
        command.Parameters["CurrentAttemptId"].Should().Be(query.CurrentAttemptId);
        foreach (var time in new[] { "SignInAt", "Since", "FailSince" })
        {
            command.ParameterTypes[time].Should().Be(System.Data.DbType.DateTime2, $"{time} must not round to DATETIME");
        }

        var repository = File.ReadAllText(Path.Combine(
            SolutionDirectory(), "Auth.Infrastructure", "Persistence", "SignInRiskReadRepository.cs"));
        repository.Should().NotContain("commandTimeout", "the deadline is the one budget");
        Regex.Matches(repository, @"CreateConnectionAsync\(cancellationToken\)").Should().HaveCount(2);
        Regex.Matches(repository, @"cancellationToken: cancellationToken\)\)").Should().HaveCount(2,
            "both commands carry the caller's deadline");
    }

    private static string MethodBody(string source, string signature, string nextSignature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, $"'{signature}' must exist");

        var end = source.IndexOf(nextSignature, start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(-1, $"'{nextSignature}' must follow '{signature}'");

        return source[start..end];
    }

    private static string ReadLoginAttemptRepository() =>
        File.ReadAllText(Path.Combine(
            SolutionDirectory(), "Auth.Infrastructure", "Persistence", "LoginAttemptRepository.cs"));

    private static string ReadDashboardRepository() =>
        File.ReadAllText(Path.Combine(
            SolutionDirectory(), "Auth.Infrastructure", "Persistence", "DashboardStatsRepository.cs"));

    private static string SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Auth.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Auth.sln not found above the test output directory.");
    }
}
