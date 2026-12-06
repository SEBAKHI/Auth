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
    public void TheResolveUpdateTouchesOnlyAnOpenCeremony()
    {
        // This predicate is the whole concurrency and idempotency story. Without
        // it a retry, a duplicate verify, or a late session-limit refusal would
        // overwrite an outcome that was already recorded.
        var resolve = MethodBody(
            ReadLoginAttemptRepository(),
            "public async Task ResolveTwoFactorCeremonyAsync",
            "public async Task<IReadOnlyList<SignInHistoryEntry>> GetSignInHistoryAsync");

        resolve.Should().Contain("UPDATE [dbo].[LoginAttempts]");
        resolve.Should().Contain("WHERE [TwoFactorChallengeId] = @ChallengeId");
        resolve.Should().Contain("AND [IsSuccessful] = 0");
        resolve.Should().Contain("AND [FailureReason] IS NULL");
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
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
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

        // The live per-address count (X12) stays.
        contract.Should().Contain("CountFailedAttemptsForUserFromIpAsync");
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
        var familiar = MethodBody(
            ReadLoginAttemptRepository(),
            "public async Task<bool> HasSucceededFromAsync",
            "public async Task<int> CleanupOldAttemptsAsync");
        var addressLeg = Section(familiar, "SELECT 1 FROM [dbo].[LoginAttempts]", "OR EXISTS");

        addressLeg.Should().Contain("[IsSuccessful] = 1");
        addressLeg.Should().Contain("[IpAddress] = @IpAddress");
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
            "public async Task<int> CountFailedAttemptsForUserFromIpAsync");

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
        var count = MethodBody(
            ReadLoginAttemptRepository(),
            "public async Task<int> CountFailedAttemptsForUserFromIpAsync",
            "public async Task<bool> HasSucceededFromAsync");

        count.Should().Contain("AND [IsSuccessful] = 0");
        count.Should().Contain("AND [FailureReason] = @WrongPassword");
        count.Should().Contain("LoginFailureReasons.InvalidPassword");
    }

    [Fact]
    public void FamiliarityByDeviceRequiresALiveSession()
    {
        // Session rows are kept for history. A device the owner forgot or an
        // administrator revoked must not stay familiar for the life of the table.
        var familiar = MethodBody(
            ReadLoginAttemptRepository(),
            "public async Task<bool> HasSucceededFromAsync",
            "public async Task<int> CleanupOldAttemptsAsync");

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
