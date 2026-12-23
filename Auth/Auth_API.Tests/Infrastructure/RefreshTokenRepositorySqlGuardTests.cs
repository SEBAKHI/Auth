using Auth.Domain.Enums;
using System.Text.RegularExpressions;
using Auth.Domain.Constants;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// Guards the refresh primitive's single write, <c>TryRotateAsync</c>.
/// <para>
/// Atomicity is four facts about the SQL, and losing any one of them silently
/// reopens a hole: without the session's own write first, in the same transaction, a
/// session that has ended gets a new token (OI-114); without <c>AND [RevokedAt] IS NULL</c>
/// two concurrent refreshes both "win" and the token chain forks; without the affected-rows
/// check the loser creates a token anyway; without the insert inside the same transaction a
/// failed insert leaves the old token revoked with no replacement, and the retry looks
/// like theft. The test project has no database, so the source text and a recording
/// connection are the units under test — until S30b proves the same on SQL Server
/// under real concurrency.
/// </para>
/// </summary>
public class RefreshTokenRepositorySqlGuardTests
{
    private static string TryRotateBody()
    {
        var source = File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth.Infrastructure", "Persistence", "RefreshTokenRepository.cs"));
        var start = source.IndexOf("public async Task<RefreshRotationOutcome> TryRotateAsync(", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "TryRotateAsync must exist in RefreshTokenRepository");
        var end = source.IndexOf("public async Task", start + 10, StringComparison.Ordinal);
        return source[start..end];
    }

    [Fact]
    public void TheRevokingUpdate_IsConditionedOnTheRowStillBeingLive()
    {
        var body = TryRotateBody();

        Regex.IsMatch(body, @"UPDATE\s+\[dbo\]\.\[RefreshTokens\][\s\S]*?WHERE\s+\[Id\]\s*=\s*@Id\s+AND\s+\[RevokedAt\]\s+IS\s+NULL")
            .Should().BeTrue("only the request that still finds the token live may rotate it");
    }

    [Fact]
    public void TheAffectedRowCount_DecidesTheWinner()
    {
        var body = TryRotateBody();

        body.Should().MatchRegex(@"var\s+revoked\s*=\s*await\s+connection\.ExecuteAsync");
        body.Should().MatchRegex(@"if\s*\(\s*revoked\s*!=\s*1\s*\)[\s\S]*?Rollback\(\)[\s\S]*?return\s+RefreshRotationOutcome\.AlreadyRevoked");
    }

    [Fact]
    public void TheReplacement_IsCreatedInsideTheSameTransaction_BeforeTheCommit()
    {
        var body = TryRotateBody();

        var begin = body.IndexOf("BeginTransaction()", StringComparison.Ordinal);
        var create = body.IndexOf("await InsertAsync(connection, transaction, replacement", StringComparison.Ordinal);
        var commit = body.IndexOf("Commit()", StringComparison.Ordinal);

        begin.Should().BeGreaterThan(0);
        create.Should().BeGreaterThan(begin);
        commit.Should().BeGreaterThan(create);
        Regex.Matches(body, @"\btransaction,").Count.Should().Be(3, "the session, the revocation and the insert must be enlisted in the transaction");
        body.Should().NotContain(".Open(", "the factory returns an already-open connection");
    }

    private static (Auth.Domain.Entities.RefreshToken Old, Auth.Domain.Entities.RefreshToken Replacement) Pair() =>
        Pair(Guid.NewGuid());

    private static (Auth.Domain.Entities.RefreshToken Old, Auth.Domain.Entities.RefreshToken Replacement) Pair(Guid? sessionId)
    {
        var old = TestHelpers.CreateRefreshToken(expiresAt: DateTime.UtcNow.AddDays(7), sessionId: sessionId);
        old.Revoke(old.UserId, TokenRevocationReasons.Rotated, "new-hash");
        var replacement = Auth.Domain.Entities.RefreshToken.Create(
            old.UserId, "new-hash", "jti", null, TimeSpan.FromDays(7), "127.0.0.1", null, old.SessionId);
        return (old, replacement);
    }

    [Fact]
    public async Task Winner_RevokesAndCreates_InOneCommittedTransaction()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var (old, replacement) = Pair();

        var won = await new RefreshTokenRepository(db).TryRotateAsync(old, replacement, CancellationToken.None);

        won.Should().Be(RefreshRotationOutcome.Rotated);
        db.Commands.Should().HaveCount(3);
        db.Commands.Should().OnlyContain(command => command.InTransaction);
        db.Commands[1].Parameters["ReplacedByTokenHash"].Should().Be("new-hash");
        db.Commands[2].CommandText.Should().Contain("sp_CreateRefreshToken");
        db.Commands[2].Parameters["SessionId"].Should().Be(old.SessionId);
        db.LastTransaction!.Committed.Should().BeTrue();
    }

    /// <summary>
    /// OI-114 T1, T2: the first statement is the session's own activity, written only while its row is live and the
    /// token's owner's. It is the check, the lock and the activity at once, so an ending either came first and nothing
    /// is written, or waits for the commit and finds the new token.
    /// </summary>
    /// <remarks>Deliberate breaks, each verified red: [EndedAt] IS NULL taken out; the statement moved out of the transaction.</remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSessionsRow_IsWrittenFirst_InTheTransactionOfTheNewToken(bool rotated)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var (old, replacement) = Pair();

        await WriteAsync(db, rotated, old, replacement);

        var first = db.Commands[0];
        first.CommandText.Should().Be(UserSessionRepository.TouchOnRefreshSql);
        first.CommandText.Should().MatchRegex(
            @"WHERE \[Id\] = @SessionId\s+AND \[UserId\] = @UserId\s+AND \[EndedAt\] IS NULL\s*$");
        first.Parameters["SessionId"].Should().Be(replacement.SessionId);
        first.Parameters["UserId"].Should().Be(replacement.UserId);
        first.Parameters["Now"].Should().Be(replacement.CreatedAt);
        first.Parameters["ExpiresAt"].Should().Be(replacement.ExpiresAt, "the session lives as long as its newest token");
        db.Commands.Should().OnlyContain(command => command.InTransaction);
        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeTrue();
    }

    /// <summary>OI-114 T1, T6: a session that ended, or has no row, or is not named by the token, gets no token.</summary>
    /// <remarks>Deliberate break, verified red: the sibling written without the session's statement.</remarks>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ASessionThatIsNotLive_GetsNoToken_AndNothingIsWritten(bool rotated, bool named)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, affectedFor: command =>
            command.CommandText.Contains("[UserSessions]", StringComparison.Ordinal) ? 0 : 1);
        var (old, replacement) = Pair(named ? Guid.NewGuid() : null);

        var created = await WriteAsync(db, rotated, old, replacement);

        created.Should().BeFalse();
        db.Commands.Should().HaveCount(named ? 1 : 0, "neither the old token's revocation nor the new token was written");
        db.Transactions.Should().ContainSingle().Which.RolledBack.Should().BeTrue();
        db.Transactions[0].Committed.Should().BeFalse();
    }

    private static async Task<bool> WriteAsync(
        RecordingDbConnectionFactory db, bool rotated, Auth.Domain.Entities.RefreshToken old, Auth.Domain.Entities.RefreshToken replacement)
    {
        var tokens = new RefreshTokenRepository(db);
        if (!rotated)
        {
            return await tokens.TryCreateSiblingAsync(replacement, CancellationToken.None);
        }

        var outcome = await tokens.TryRotateAsync(old, replacement, CancellationToken.None);
        outcome.Should().BeOneOf(RefreshRotationOutcome.Rotated, RefreshRotationOutcome.SessionEnded);
        return outcome == RefreshRotationOutcome.Rotated;
    }

    [Fact]
    public async Task Loser_CreatesNothing_AndRollsBack()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0, affectedFor: command =>
            command.CommandText.Contains("[UserSessions]", StringComparison.Ordinal) ? 1 : 0);
        var (old, replacement) = Pair();

        var won = await new RefreshTokenRepository(db).TryRotateAsync(old, replacement, CancellationToken.None);

        won.Should().Be(RefreshRotationOutcome.AlreadyRevoked);
        db.Commands.Should().HaveCount(2);
        db.LastTransaction!.Committed.Should().BeFalse();
        db.LastTransaction.RolledBack.Should().BeTrue();
    }

    [Fact]
    public async Task FailedInsert_NeverCommitsTheRevocation()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            throwOn: command => command.CommandText.Contains("sp_CreateRefreshToken", StringComparison.Ordinal)
                ? new InvalidOperationException("insert failed")
                : null);
        var (old, replacement) = Pair();

        var act = () => new RefreshTokenRepository(db).TryRotateAsync(old, replacement, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        db.LastTransaction!.Committed.Should().BeFalse(
            "an uncommitted transaction is rolled back on disposal, so the old token stays live");
    }

    // ------------------------------------------------------------------
    // OI-58: the granted scope rides the POSITIONAL procedure call. A site that
    // drops it loses the grant on that path only — for TryRotateAsync, every
    // rotated token and race sibling — and no handler test can see it.
    // ------------------------------------------------------------------

    private static string RepositorySource() => File.ReadAllText(Path.Combine(
        ApiSourceScan.SolutionDirectory(), "Auth.Infrastructure", "Persistence", "RefreshTokenRepository.cs"));

    private static string ProcedureSource() => File.ReadAllText(Path.Combine(
        ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "StoredProcedures", "Authentication", "sp_CreateRefreshToken.sql"));

    // OI-154 appended @IdpSessionId after @Scope, by the same rule: last, with a
    // default, so each earlier API's shorter positional call keeps working. OI-171
    // appended @RequiresClientAuthentication after it, by the same rule again.
    [Fact]
    public void EveryCallOfTheProcedure_PassesScopeThenTheIdpSessionLast()
    {
        var calls = Regex.Matches(RepositorySource(), @"EXEC \[dbo\]\.\[sp_CreateRefreshToken\][^""]*")
            .Select(match => match.Value)
            .ToList();

        calls.Should().ContainSingle("a sign-in, a rotation and a sibling write their token through one insert");
        calls.Should().OnlyContain(
            call => call.TrimEnd().EndsWith("@SessionId, @Scope, @IdpSessionId, @RequiresClientAuthentication", StringComparison.Ordinal),
            "the call is positional, so @Scope, @IdpSessionId and @RequiresClientAuthentication must sit where the procedure declares them: last, in that order");
    }

    [Fact]
    public void TheProcedure_DeclaresScopeThenTheIdpSessionLastWithDefaults_AndInsertsThem()
    {
        var procedure = ProcedureSource();
        var parameters = procedure[..procedure.IndexOf("\nAS", StringComparison.Ordinal)];

        // Last, with defaults: the eight-argument call of the API before scopes and
        // the nine-argument call of the API before OI-154 both keep working.
        Regex.IsMatch(parameters, @"@Scope\s+NVARCHAR\(200\)\s*=\s*NULL\s*,(\s*--[^\n]*\n)*\s*@IdpSessionId\s+UNIQUEIDENTIFIER\s*=\s*NULL\s*,(\s*--[^\n]*\n)*\s*@RequiresClientAuthentication\s+BIT\s*=\s*NULL\s*$")
            .Should().BeTrue("@Scope, @IdpSessionId then @RequiresClientAuthentication are the last parameters, each defaulting to NULL");
        Regex.IsMatch(procedure, @"\[ExpiresAt\],\s*\[Scope\],\s*\[IdpSessionId\],\s*\[RequiresClientAuthentication\]\s*\)").Should().BeTrue("the insert names the columns");
        Regex.IsMatch(procedure, @"@ExpiresAt,\s*@Scope,\s*@IdpSessionId,\s*@RequiresClientAuthentication\s*\)").Should().BeTrue("and writes the parameters into them");
    }

    [Fact]
    public async Task ASibling_SendsTheGrant()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var token = Auth.Domain.Entities.RefreshToken.Create(
            Guid.NewGuid(), "hash", "jti", Guid.NewGuid(), TimeSpan.FromDays(7), "127.0.0.1", null,
            Guid.NewGuid(), "openid email");

        await new RefreshTokenRepository(db).TryCreateSiblingAsync(token, CancellationToken.None);

        db.LastCommand!.Parameters["Scope"].Should().Be("openid email");
    }

    [Fact]
    public async Task TryRotateAsync_SendsTheReplacementsGrant()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var old = TestHelpers.CreateRefreshToken(expiresAt: DateTime.UtcNow.AddDays(7), sessionId: Guid.NewGuid());
        old.Revoke(old.UserId, TokenRevocationReasons.Rotated, "new-hash");
        var replacement = Auth.Domain.Entities.RefreshToken.Create(
            old.UserId, "new-hash", "jti", Guid.NewGuid(), TimeSpan.FromDays(7), "127.0.0.1", null,
            old.SessionId, "openid phone");

        await new RefreshTokenRepository(db).TryRotateAsync(old, replacement, CancellationToken.None);

        db.LastCommand!.Parameters["Scope"].Should().Be("openid phone");
    }

    [Fact]
    public async Task GetByTokenHashAsync_ReadsTheGrantBack()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 0,
            rowFor: _ => new
            {
                Id = Guid.NewGuid(),
                UserId = Guid.NewGuid(),
                TokenHash = "hash",
                JwtId = "jti",
                ApplicationId = Guid.NewGuid(),
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddDays(7),
                Scope = "openid profile"
            });

        var token = await new RefreshTokenRepository(db).GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf(CredentialPurpose.RefreshToken, "hash"), CancellationToken.None);

        token!.Scope.Should().Be("openid profile");
    }
}
