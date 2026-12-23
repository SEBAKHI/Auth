using System.Text.RegularExpressions;
using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// S08 T7, the store half: switching the factor on upgrades the session the code was
/// entered in — its row and its SSO session — INSIDE the enable transaction. The
/// factor row and the account flag must each match exactly one row (A3d); the session
/// upgrades may match none (contract A4's exception), which is logged and committed.
/// </summary>
public class EnableTwoFactorSessionUpgradeTests
{
    private const long Step = 59_313_872;
    private static readonly Guid SessionId = Guid.NewGuid();

    private readonly Mock<ILogger<TwoFactorStateStore>> _logger = new();

    private static bool Writes(RecordedCommand command, string table) =>
        Regex.IsMatch(command.CommandText, $@"^\s*UPDATE\s+\[dbo\]\.\[{table}\]");

    // The statement that switches the factor on and claims the code's step.
    private static bool ClaimsTheStep(RecordedCommand command) =>
        command.CommandText.Contains("[LastUsedTimeStep] < @Step", StringComparison.Ordinal);

    private Task<LoginCommitOutcome> Enable(RecordingDbConnectionFactory db, Guid userId, string? idpHash) =>
        new TwoFactorStateStore(db, _logger.Object).TryEnableAsync(
            userId, "v2:ciphertext", "[]", Step, null,
            new SessionUpgrade(SessionId, idpHash is null ? null : FakeCredentialHasher.CandidatesOf(CredentialPurpose.IdpSession, idpHash), AuthenticationMethods.Totp), CancellationToken.None);

    private void VerifyWarning(string text, Times times) =>
        _logger.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains(text)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times);

    [Fact]
    public async Task Enable_UpgradesTheSsoSession_UnderEveryCandidate_InsideItsTransaction()
    {
        // S11 (fact 6): the cookie's session may be stored under the legacy form or a
        // subkey; the upgrade matches either, in the same transaction, with no Open().
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1, rowFor: IdpLinkDoubles.Row);

        var outcome = await new TwoFactorStateStore(db, _logger.Object).TryEnableAsync(
            userId, "v2:ciphertext", "[]", Step, null,
            new SessionUpgrade(SessionId, FakeCredentialHasher.CandidatesOf(CredentialPurpose.IdpSession, "subkey-hash", "legacy-hash"), AuthenticationMethods.Totp),
            CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.Committed);
        var sso = db.Commands.Single(c => Writes(c, "IdpSessions"));
        Regex.Replace(sso.CommandText, @"\s+", " ").Should().Contain("WHERE [TokenHash] IN (@IdpHashes1,@IdpHashes2)");
        sso.Parameters["IdpHashes1"].Should().Be("subkey-hash");
        sso.Parameters["IdpHashes2"].Should().Be("legacy-hash");
        sso.InTransaction.Should().BeTrue();
        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeTrue();
    }

    [Fact]
    public async Task Enable_UpgradesTheSessionAndTheSsoSession_InsideItsTransaction()
    {
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1, rowFor: IdpLinkDoubles.Row);

        (await Enable(db, userId, "idp-hash")).Should().Be(LoginCommitOutcome.Committed);

        db.Commands.Select(c => Writes(c, "TwoFactorAuth") ? "factor" : Writes(c, "Users") ? "flag"
                : Writes(c, "UserSessions") ? "session" : Writes(c, "IdpSessions") ? "sso"
                : c.CommandText == TwoFactorStateStore.LinkedIdpSessionsSql ? "link" : c.CommandText)
            .Should().Equal(["factor", "session", "link", "sso", "flag"], "the account's own row last (OI-114)");
        db.Commands.Should().OnlyContain(c => c.InTransaction, "the upgrades belong to the enable transaction");
        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeTrue();

        var session = db.Commands.Single(c => Writes(c, "UserSessions"));
        session.Parameters["SessionId"].Should().Be(SessionId);
        session.Parameters["UserId"].Should().Be(userId);
        session.Parameters["Method"].Should().Be(AuthenticationMethods.Totp.Value);
        var sso = db.Commands.Single(c => Writes(c, "IdpSessions"));
        sso.Parameters["IdpHashes1"].Should().Be("idp-hash");
        sso.Parameters["UserId"].Should().Be(userId);
        VerifyWarning("NotUpgraded", Times.Never());
    }

    [Fact]
    public async Task Enable_FactorRowLost_RollsBack_BeforeAnyUpgrade()
    {
        // A3d matched nothing: nothing is committed, and no session is upgraded on
        // the strength of a factor that did not switch on.
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => command.CommandText.TrimStart().StartsWith("SELECT [IsEnabled]", StringComparison.Ordinal)
                ? new { IsEnabled = false }
                : null,
            affectedFor: command => ClaimsTheStep(command) ? 0 : 1);

        (await Enable(db, Guid.NewGuid(), "idp-hash")).Should().Be(LoginCommitOutcome.FactorLost);

        db.Commands.Should().NotContain(c => Writes(c, "UserSessions") || Writes(c, "IdpSessions"));
        db.Transactions.Should().ContainSingle().Which.RolledBack.Should().BeTrue();
    }

    [Fact]
    public async Task Enable_AccountFlagLost_RollsBack_TheUpgradesWithIt()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => command.CommandText.TrimStart().StartsWith("SELECT [IsEnabled]", StringComparison.Ordinal)
                ? new { IsEnabled = false }
                : null,
            affectedFor: command => Writes(command, "Users") ? 0 : 1);

        (await Enable(db, Guid.NewGuid(), null)).Should().Be(LoginCommitOutcome.FactorLost);

        db.Commands.Should().ContainSingle(c => Writes(c, "UserSessions")).Which.InTransaction.Should().BeTrue(
            "the session is written before the account's row, and goes back with it");
        db.Transactions.Should().ContainSingle().Which.RolledBack.Should().BeTrue();
        db.Transactions[0].Committed.Should().BeFalse();
    }

    [Fact]
    public async Task Enable_SessionUpgradesMatchNothing_LogAndStillCommit()
    {
        // The A4 exception: the session may have ended meanwhile and
        // the cookie may not arrive, so an upgrade matching no row never stops the
        // factor switching on. It is logged.
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: IdpLinkDoubles.Row,
            affectedFor: command => Writes(command, "UserSessions") || Writes(command, "IdpSessions") ? 0 : 1);

        (await Enable(db, Guid.NewGuid(), "idp-hash")).Should().Be(LoginCommitOutcome.Committed);

        db.Commands.Should().ContainSingle(c => Writes(c, "IdpSessions"), "the upgrade was sent, and matched nothing");
        db.Transactions.Should().ContainSingle().Which.Committed.Should().BeTrue();
        VerifyWarning("TwoFactor.SessionNotUpgraded", Times.Once());
        VerifyWarning("TwoFactor.IdpSessionNotUpgraded", Times.Once());
    }

    [Fact]
    public async Task Enable_NoSsoCookie_UpgradesTheRowOnly_AndSaysWhy()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        (await Enable(db, Guid.NewGuid(), null)).Should().Be(LoginCommitOutcome.Committed);

        db.Commands.Should().Contain(c => Writes(c, "UserSessions"));
        db.Commands.Should().NotContain(c => Writes(c, "IdpSessions"));
        VerifyWarning("the request carried no SSO cookie", Times.Once());
    }
}
