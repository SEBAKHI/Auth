using System.Text.RegularExpressions;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// Guards the statements that switch the second factor on and off and replace a
/// pending secret. Each is one conditional statement — or one transaction of them
/// with the account flag — whose affected-row count is the decision, so a request
/// that read the factor a moment ago cannot act on what it read.
/// <para>
/// The test project has no database, so the SQL the store sends and a recording
/// connection are the units under test — until S30b proves the same on SQL Server.
/// Statements are compared whole, with brackets removed and whitespace collapsed:
/// a fragment check keeps passing when an AND becomes an OR anywhere it does not
/// look.
/// </para>
/// </summary>
public class TwoFactorStateStoreSqlTests
{
    private const long Step = 59_313_872;
    private const string SecretSeen = "v2:ciphertext-as-read";
    private const string NewCodes = "[\"h1\",\"h2\"]";
    private const string OldCodes = "[ \"h1\", \"h2\", \"h3\" ]";

    private const string ExpectedEnable =
        "UPDATE dbo.TwoFactorAuth SET IsEnabled = 1, EnabledAt = SYSUTCDATETIME(), RecoveryCodes = @RecoveryCodes, "
        + "RecoveryCodesQualified = 1, "
        + "FailedAttempts = 0, LockedUntil = NULL, LastUsedAt = SYSUTCDATETIME(), ModifiedAt = SYSUTCDATETIME(), "
        + "LastUsedTimeStep = @Step "
        + "WHERE UserId = @UserId AND IsEnabled = 0 AND EmailCodeEnabledAt IS NULL AND SecretKey = @SecretSeen "
        + "AND (LastUsedTimeStep IS NULL OR LastUsedTimeStep < @Step)";

    private const string ExpectedRemoveWithTotp =
        "DELETE FROM dbo.TwoFactorAuth "
        + "WHERE UserId = @UserId AND IsEnabled = 1 "
        + "AND (LastUsedTimeStep IS NULL OR LastUsedTimeStep < @Step)";

    private const string ExpectedRemoveWithRecoveryCode =
        "DELETE FROM dbo.TwoFactorAuth WHERE UserId = @UserId AND IsEnabled = 1 AND RecoveryCodes = @OldCodes";

    private const string ExpectedAccountFlag =
        "UPDATE dbo.Users SET IsTwoFactorEnabled = @IsTwoFactorEnabled, ModifiedAt = SYSUTCDATETIME(), ModifiedBy = @UserId "
        + "WHERE Id = @UserId";

    private const string ExpectedRotate =
        "UPDATE dbo.TwoFactorAuth SET SecretKey = @SecretKey, LastUsedTimeStep = NULL, ModifiedAt = SYSUTCDATETIME() "
        + "WHERE UserId = @UserId AND IsEnabled = 0";

    private const string ExpectedInsert =
        "INSERT INTO dbo.TwoFactorAuth (Id, UserId, SecretKey, IsEnabled, FailedAttempts, CreatedAt) "
        + "VALUES (@Id, @UserId, @SecretKey, 0, 0, SYSUTCDATETIME())";

    private const string ExpectedReadIsEnabled = "SELECT IsEnabled FROM dbo.TwoFactorAuth WHERE UserId = @UserId";

    // S08: the session upgrades, normalized. ISNULL because NULL | @Method is NULL;
    // only the caller's own live row, and the live SSO session the cookie names.
    private const string ExpectedUserSessionUpgrade =
        "UPDATE dbo.UserSessions SET AuthMethods = ISNULL(AuthMethods, 0) | @Method "
        + "WHERE Id = @SessionId AND UserId = @UserId AND EndedAt IS NULL";

    // OI-96: and only the SSO session the caller's own sign-in was minted with, as its
    // refresh tokens name it; the cookie alone could name another live session of the user.
    // OI-114: the tokens are read in a statement of their own, before the row is written.
    private const string ExpectedLinkedIdpSessions =
        "SELECT DISTINCT rt.IdpSessionId FROM dbo.RefreshTokens rt WITH (FORCESEEK (IX_RefreshTokens_UserId (UserId))) "
        + "WHERE rt.UserId = @UserId AND rt.SessionId = @SessionId AND rt.IdpSessionId IS NOT NULL";

    private const string ExpectedIdpSessionUpgrade =
        "UPDATE dbo.IdpSessions SET AuthMethods = ISNULL(AuthMethods, 0) | @Method "
        + "WHERE TokenHash IN (@IdpHashes1) AND UserId = @UserId AND RevokedAt IS NULL "
        + "AND Id IN (@Linked1)";

    private const string ExpectedHasEnabledFactor =
        "SELECT CAST(CASE WHEN EXISTS ( SELECT 1 FROM dbo.TwoFactorAuth WHERE UserId = @UserId AND IsEnabled = 1) THEN 1 ELSE 0 END AS BIT)";

    private static string Sql(RecordedCommand command) =>
        Regex.Replace(command.CommandText.Replace("[", string.Empty).Replace("]", string.Empty), @"\s+", " ").Trim();

    private static bool Writes(RecordedCommand command, string table) =>
        Regex.IsMatch(command.CommandText, $@"^\s*(UPDATE|DELETE FROM)\s+\[dbo\]\.\[{table}\]");

    // A statement that claims a TOTP step: its affected-row count is the answer.
    private static bool ClaimsTheStep(RecordedCommand command) =>
        command.CommandText.Contains("[LastUsedTimeStep] < @Step", StringComparison.Ordinal);

    // The step claim refused (the step was not newer), every other statement matched.
    private static int StepRefused(RecordedCommand command) => ClaimsTheStep(command) ? 0 : 1;

    private static bool IsTheRead(RecordedCommand command) =>
        command.CommandText.TrimStart().StartsWith("SELECT [IsEnabled]", StringComparison.Ordinal);

    private static Task<LoginCommitOutcome> Enable(
        TwoFactorStateStore store, Guid userId, Guid? bindCodeId = null) =>
        store.TryEnableAsync(
            userId, SecretSeen, NewCodes, Step, bindCodeId,
            new SessionUpgrade(Guid.NewGuid(), null, AuthenticationMethods.Totp), CancellationToken.None);

    // ── A4: the factor row and the account flag in one transaction ──────────

    [Fact]
    public async Task Lifecycle_OneTransaction()
    {
        var userId = Guid.NewGuid();

        // Enable, both statements matched: both inside one transaction, committed.
        var enabled = new RecordingDbConnectionFactory(affectedRows: 1);
        (await Enable(new TwoFactorStateStore(enabled), userId)).Should().Be(LoginCommitOutcome.Committed);
        // S08: the session the code was entered in is upgraded inside the same transaction
        // (no SSO cookie here, so no SSO session statement), and the account's own row is
        // taken last (OI-114): a refresh holds the session's row before it needs that one.
        enabled.Commands.Should().HaveCount(3);
        enabled.Commands.Should().OnlyContain(command => command.InTransaction,
            "the factor row and the account flag must change together or not at all");
        Writes(enabled.Commands[0], "TwoFactorAuth").Should().BeTrue("the factor row first");
        Writes(enabled.Commands[1], "UserSessions").Should().BeTrue("then the session the code was entered in");
        Writes(enabled.Commands[2], "Users").Should().BeTrue("and the account row last");
        enabled.Commands[2].Parameters["IsTwoFactorEnabled"].Should().Be(true);
        enabled.Transactions.Should().ContainSingle();
        enabled.LastTransaction!.Committed.Should().BeTrue();

        // Disable, both statements matched: likewise.
        var disabled = new RecordingDbConnectionFactory(affectedRows: 1);
        (await new TwoFactorStateStore(disabled).TryDisableAsync(userId, SecondFactorProof.Totp(Step), keepWhilePasskeysLive: false, CancellationToken.None))
            .Should().Be(LoginCommitOutcome.Committed);
        disabled.Statements.Should().HaveCount(2);
        disabled.Commands.Should().OnlyContain(command => command.InTransaction);
        Writes(disabled.Statements[0], "TwoFactorAuth").Should().BeTrue();
        Writes(disabled.Statements[1], "Users").Should().BeTrue();
        disabled.Statements[1].Parameters["IsTwoFactorEnabled"].Should().Be(false);
        disabled.LastTransaction!.Committed.Should().BeTrue();

        // The account row matched nothing: the factor change rolls back with it,
        // in either direction — a flag and a row that disagree are never committed.
        foreach (var run in new Func<TwoFactorStateStore, Task<LoginCommitOutcome>>[]
                 {
                     store => Enable(store, userId),
                     store => store.TryDisableAsync(userId, SecondFactorProof.RecoveryCode(OldCodes, NewCodes, qualified: true), keepWhilePasskeysLive: false, CancellationToken.None),
                 })
        {
            var lost = new RecordingDbConnectionFactory(
                affectedRows: 1,
                affectedFor: command => Writes(command, "Users") ? 0 : 1);

            (await run(new TwoFactorStateStore(lost))).Should().Be(LoginCommitOutcome.FactorLost);
            lost.Commands.Where(command => Writes(command, "TwoFactorAuth") || Writes(command, "Users"))
                .Should().HaveCount(2).And.OnlyContain(command => command.InTransaction);
            lost.LastTransaction!.Committed.Should().BeFalse();
            lost.LastTransaction.RolledBack.Should().BeTrue();
        }
    }

    [Fact]
    public async Task Lifecycle_FactorRowRefused_NeverTouchesTheFlag_AndNamesTheRefusalAfterTheRollback()
    {
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => IsTheRead(command) ? new { IsEnabled = true } : null,
            affectedFor: StepRefused);

        var outcome = await new TwoFactorStateStore(db)
            .TryDisableAsync(userId, SecondFactorProof.Totp(Step), keepWhilePasskeysLive: false, CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.StepReused, "the factor is on, so only the step held it back");
        db.Statements.Should().HaveCount(2, "the refused removal, then the read that names the refusal");
        db.Commands.Should().NotContain(command => Writes(command, "Users"),
            "a removal that matched nothing changes no flag");
        db.LastTransaction!.Committed.Should().BeFalse();
        db.LastTransaction.RolledBack.Should().BeTrue();
        db.Statements[1].InTransaction.Should().BeFalse("the refusal is named once nothing is held");
        Sql(db.Statements[1]).Should().Be(ExpectedReadIsEnabled);
    }

    // ── A3d: switching the factor on ────────────────────────────────────────

    [Fact]
    public async Task Enable_ComparesStoredSecret()
    {
        // The pending row is enabled only while it holds the ciphertext the code
        // was checked against — the text as read: the encryption uses a random
        // nonce, so a re-encryption of the same secret would never compare equal.
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        await Enable(new TwoFactorStateStore(db), userId);

        var enable = db.Commands[0];
        Sql(enable).Should().Be(ExpectedEnable);
        enable.Parameters["SecretSeen"].Should().Be(SecretSeen);
        enable.Parameters["UserId"].Should().Be(userId);
        enable.Parameters["RecoveryCodes"].Should().Be(NewCodes);
        enable.Parameters["Step"].Should().Be(Step, "the code that switched the factor on is claimed in the same statement");
        enable.Parameters.Keys.Should().BeEquivalentTo(["UserId", "SecretSeen", "RecoveryCodes", "Step"]);
        Sql(db.Commands[^1]).Should().Be(ExpectedAccountFlag);
    }

    [Theory]
    [InlineData(true, LoginCommitOutcome.AlreadyEnabled)]
    [InlineData(false, LoginCommitOutcome.FactorLost)]
    public async Task Enable_Refused_IsNamedByAReadAfterTheRollback(bool isEnabled, LoginCommitOutcome expected)
    {
        // A concurrent enable won (the factor is on), or the pending secret was
        // replaced (it is off but no longer the one seen): nothing was written.
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => IsTheRead(command) ? new { IsEnabled = isEnabled } : null,
            affectedFor: StepRefused);

        var outcome = await Enable(new TwoFactorStateStore(db), Guid.NewGuid());

        outcome.Should().Be(expected);
        db.Commands.Should().HaveCount(2);
        db.Commands.Should().NotContain(command => Writes(command, "Users"));
        db.LastTransaction!.RolledBack.Should().BeTrue();
        db.Commands[1].InTransaction.Should().BeFalse();
    }

    // ── X02 PR B: the emailed code that a first factor needs ────────────────

    private const string ExpectedBindCodeConsume =
        "UPDATE dbo.TwoFactorBindCodes SET UsedAt = SYSUTCDATETIME(), AttemptCount = AttemptCount - 1 "
        + "WHERE Id = @Id AND UsedAt IS NULL";

    [Fact]
    public async Task Enable_WithBindCode_ConsumesTheCodeFirst_InsideTheTransaction()
    {
        // One code binds at most one factor, and only a bind that commits spends
        // it: the code row is the first statement of the very transaction that
        // switches the factor on, before the factor row — the order a sign-in
        // takes its challenge in.
        var userId = Guid.NewGuid();
        var codeId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var outcome = await Enable(new TwoFactorStateStore(db), userId, bindCodeId: codeId);

        outcome.Should().Be(LoginCommitOutcome.Committed);
        // S08 adds the session upgrade, before the account's own row (OI-114).
        db.Commands.Should().HaveCount(4);
        db.Commands.Should().OnlyContain(command => command.InTransaction,
            "the code, the factor row and the account flag change together or not at all");
        Sql(db.Commands[0]).Should().Be(ExpectedBindCodeConsume);
        db.Commands[0].Parameters["Id"].Should().Be(codeId);
        Sql(db.Commands[1]).Should().Be(ExpectedEnable);
        Sql(db.Commands[2]).Should().Be(ExpectedUserSessionUpgrade);
        Sql(db.Commands[3]).Should().Be(ExpectedAccountFlag);
        db.Transactions.Should().ContainSingle();
        db.LastTransaction!.Committed.Should().BeTrue();
    }

    [Fact]
    public async Task Enable_BindCodeSpentFirst_RollsBack_WithoutNamingTheFactor()
    {
        // A concurrent request spent the code first. Nothing is written, and the
        // factor is not read: naming it would answer "set up again" or "already
        // on" to what is a code problem.
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => IsTheRead(command) ? new { IsEnabled = false } : null,
            affectedFor: command => Writes(command, "TwoFactorBindCodes") ? 0 : 1);

        var outcome = await Enable(new TwoFactorStateStore(db), Guid.NewGuid(), bindCodeId: Guid.NewGuid());

        outcome.Should().Be(LoginCommitOutcome.ChallengeLost);
        db.Commands.Should().ContainSingle("the refused consumption is the only statement")
            .Which.InTransaction.Should().BeTrue();
        db.Commands.Should().NotContain(command => IsTheRead(command));
        db.Commands.Should().NotContain(command => Writes(command, "TwoFactorAuth") || Writes(command, "Users"));
        db.LastTransaction!.RolledBack.Should().BeTrue();
        db.LastTransaction.Committed.Should().BeFalse();
    }

    [Fact]
    public async Task Enable_WithBindCode_FactorRefused_RollsTheCodeBackUnspent()
    {
        // The code was consumed, then the factor row matched nothing (another tab
        // won, or the secret was replaced): the rollback gives the code back, so
        // the user can still use it, and the refusal is named after it.
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => IsTheRead(command) ? new { IsEnabled = true } : null,
            affectedFor: StepRefused);

        var outcome = await Enable(new TwoFactorStateStore(db), Guid.NewGuid(), bindCodeId: Guid.NewGuid());

        outcome.Should().Be(LoginCommitOutcome.AlreadyEnabled);
        Sql(db.Commands[0]).Should().Be(ExpectedBindCodeConsume);
        db.Commands[0].InTransaction.Should().BeTrue();
        db.Commands.Should().NotContain(command => Writes(command, "Users"));
        db.LastTransaction!.RolledBack.Should().BeTrue("the consumption is undone with the refused bind");
        db.LastTransaction.Committed.Should().BeFalse();
        db.Commands[^1].InTransaction.Should().BeFalse("the refusal is named once nothing is held");
    }

    [Fact]
    public async Task Enable_WithoutBindCode_TouchesNoCode()
    {
        // Email off: the bind needs no code and none is consumed.
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        (await Enable(new TwoFactorStateStore(db), Guid.NewGuid())).Should().Be(LoginCommitOutcome.Committed);

        db.Commands.Should().NotContain(command => command.CommandText.Contains("TwoFactorBindCodes", StringComparison.Ordinal));
    }

    // ── Switching the factor off ────────────────────────────────────────────

    [Fact]
    public async Task Disable_Totp_RemovesOnlyWhileTheStepIsNewer()
    {
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        await new TwoFactorStateStore(db).TryDisableAsync(userId, SecondFactorProof.Totp(Step), keepWhilePasskeysLive: false, CancellationToken.None);

        var remove = db.Statements[0];
        Sql(remove).Should().Be(ExpectedRemoveWithTotp);
        remove.Parameters["UserId"].Should().Be(userId);
        remove.Parameters["Step"].Should().Be(Step);
        remove.Parameters.Keys.Should().BeEquivalentTo(["UserId", "Step"]);
        Sql(db.Statements[1]).Should().Be(ExpectedAccountFlag);
        db.Statements[1].Parameters["UserId"].Should().Be(userId);
    }

    [Fact]
    public async Task Disable_RecoveryCode_RemovesOnlyWhileTheSetIsTheOneChecked()
    {
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var outcome = await new TwoFactorStateStore(db)
            .TryDisableAsync(userId, SecondFactorProof.RecoveryCode(OldCodes, NewCodes, qualified: true), keepWhilePasskeysLive: false, CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.Committed);
        var remove = db.Statements[0];
        Sql(remove).Should().Be(ExpectedRemoveWithRecoveryCode);
        remove.Parameters["OldCodes"].Should().Be(OldCodes, "the comparison uses the text exactly as loaded");
        remove.Parameters.Keys.Should().NotContain("Step", "a recovery code has no time step");
    }

    /// <summary>
    /// REVIEW-FIXES 150 F19 (D-150-5 (a)): with email off, the switch-off reads the live passkeys
    /// of the RP ID in force inside its own transaction, under the account's lock. A passkey
    /// registration takes that lock too, so of the two at the same moment the second sees what the
    /// first left; a live passkey keeps the factor, and nothing is written.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the check inside the transaction dropped.</remarks>
    [Fact]
    public async Task Disable_WithEmailOff_ReadsThePasskeysInItsTransaction_AndOneKeepsTheFactor()
    {
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            scalarFor: command => command.CommandText.Contains("[UserPasskeys]", StringComparison.Ordinal) ? true : null);
        var store = new TwoFactorStateStore(
            db,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TwoFactorStateStore>.Instance,
            new Auth.Application.Configuration.PasskeyRpIdAtStartup(PasskeyTestDoubles.RpId),
            PasskeyTestDoubles.Schema());

        var outcome = await store.TryDisableAsync(userId, SecondFactorProof.Totp(Step), keepWhilePasskeysLive: true, CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.PasskeysStillLive);
        Sql(db.Statements[0]).Should().Be(ExpectedRemoveWithTotp);
        var check = db.Statements[1];
        Sql(check).Should().Contain("FROM dbo.UserPasskeys WITH (FORCESEEK)")
            .And.Contain("UserId = @UserId AND RpId = @RpId AND RevokedAt IS NULL AND IsUserVerified = 1");
        check.Parameters["UserId"].Should().Be(userId);
        check.Parameters["RpId"].Should().Be(PasskeyTestDoubles.RpId);
        check.InTransaction.Should().BeTrue("inside the switch-off's own transaction");
        db.Commands.Should().NotContain(command => Writes(command, "Users"), "the account flag is not cleared");
        db.LastTransaction!.RolledBack.Should().BeTrue();
    }

    /// <summary>
    /// With email on, or where no passkey of the RP ID in force can exist (no RP ID set), the
    /// switch-off reads no passkey: the statements before S20.
    /// </summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Disable_WithEmailOnOrNoRpId_ReadsNoPasskey(bool keepWhilePasskeysLive, bool rpIdSet)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var store = new TwoFactorStateStore(
            db,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TwoFactorStateStore>.Instance,
            rpIdSet ? new Auth.Application.Configuration.PasskeyRpIdAtStartup(PasskeyTestDoubles.RpId) : Auth.Application.Configuration.PasskeyRpIdAtStartup.None,
            PasskeyTestDoubles.Schema());

        var outcome = await store.TryDisableAsync(Guid.NewGuid(), SecondFactorProof.Totp(Step), keepWhilePasskeysLive, CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.Committed);
        db.Commands.Should().NotContain(command => command.CommandText.Contains("UserPasskeys", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, true, LoginCommitOutcome.StepReused)]
    [InlineData(true, false, LoginCommitOutcome.FactorLost)]
    [InlineData(false, true, LoginCommitOutcome.RecoveryCodesChanged)]
    [InlineData(false, false, LoginCommitOutcome.FactorLost)]
    public async Task Disable_Refused_IsNamedByAReadAfterTheRollback(bool totp, bool isEnabled, LoginCommitOutcome expected)
    {
        var proof = totp ? SecondFactorProof.Totp(Step) : SecondFactorProof.RecoveryCode(OldCodes, NewCodes, qualified: true);
        var db = new RecordingDbConnectionFactory(
            affectedRows: 0,
            rowFor: command => IsTheRead(command) ? new { IsEnabled = isEnabled } : null);

        var outcome = await new TwoFactorStateStore(db).TryDisableAsync(Guid.NewGuid(), proof, keepWhilePasskeysLive: false, CancellationToken.None);

        outcome.Should().Be(expected);
        db.Commands.Should().NotContain(command => Writes(command, "Users"));
        db.LastTransaction!.RolledBack.Should().BeTrue();
    }

    [Fact]
    public void TheEntity_CarriesNoStep()
    {
        // Only the step claim writes LastUsedTimeStep, so the step can only rise.
        // The entity carries none, so nothing built from a read can put an older
        // step back (the guard that left with the whole-row repository, X12 PR B).
        typeof(TwoFactorAuth).GetProperty("LastUsedTimeStep").Should().BeNull();
    }

    // ── A3e: replacing a pending secret ────────────────────────────────────

    [Fact]
    public async Task Rotate_HasNoDelete()
    {
        // The pending row is rotated in place: its failure count and lock stay, so
        // starting setup again does not clear what guessing at enable earned. An
        // enabled factor matches nothing.
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var stored = await new TwoFactorStateStore(db).TryStorePendingSecretAsync(userId, "v2:new", CancellationToken.None);

        stored.Should().BeTrue();
        db.Commands.Should().ContainSingle("one conditional statement decides");
        Sql(db.Commands[0]).Should().Be(ExpectedRotate);
        db.Commands[0].Parameters["SecretKey"].Should().Be("v2:new");
        db.Commands[0].Parameters["UserId"].Should().Be(userId);
        db.Commands.Should().NotContain(command => command.CommandText.Contains("DELETE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Rotate_EnabledFactor_WritesNothing()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 0,
            rowFor: command => IsTheRead(command) ? new { IsEnabled = true } : null);

        var stored = await new TwoFactorStateStore(db).TryStorePendingSecretAsync(Guid.NewGuid(), "v2:new", CancellationToken.None);

        stored.Should().BeFalse("the factor is in use; setup never replaces its secret");
        db.Commands.Select(Sql).Should().Equal(ExpectedRotate, ExpectedReadIsEnabled);
    }

    [Fact]
    public async Task Rotate_NoRow_InsertsThePendingFactor()
    {
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 0, rowFor: _ => null, affectedFor: command =>
            command.CommandText.Contains("INSERT", StringComparison.Ordinal) ? 1 : 0);

        var stored = await new TwoFactorStateStore(db).TryStorePendingSecretAsync(userId, "v2:new", CancellationToken.None);

        stored.Should().BeTrue();
        db.Commands.Select(Sql).Should().Equal(ExpectedRotate, ExpectedReadIsEnabled, ExpectedInsert);
        db.Commands[2].Parameters["UserId"].Should().Be(userId);
        db.Commands[2].Parameters["SecretKey"].Should().Be("v2:new");
    }

    [Theory]
    [InlineData(2601, 1, true)]
    [InlineData(2627, 1, true)]
    [InlineData(2627, 0, false)]
    public async Task Rotate_InsertLosesToAConcurrentSetup_RotatesOnce(int sqlError, int secondRotation, bool expected)
    {
        // Another setup inserted the user's row between the read and the insert: the
        // unique constraint refuses this one, which takes the row over by rotating it
        // once — or finds it enabled meanwhile, and writes nothing.
        var rotations = 0;
        var db = new RecordingDbConnectionFactory(
            affectedRows: 0,
            rowFor: _ => null,
            throwOn: command => command.CommandText.Contains("INSERT", StringComparison.Ordinal)
                ? SqlExceptions.WithNumber(sqlError)
                : null,
            affectedFor: command => command.CommandText.Contains("[SecretKey] = @SecretKey", StringComparison.Ordinal)
                ? (rotations++ == 0 ? 0 : secondRotation)
                : 0);

        var stored = await new TwoFactorStateStore(db).TryStorePendingSecretAsync(Guid.NewGuid(), "v2:new", CancellationToken.None);

        stored.Should().Be(expected);
        db.Commands.Select(Sql).Should().Equal(ExpectedRotate, ExpectedReadIsEnabled, ExpectedInsert, ExpectedRotate);
    }

    [Fact]
    public async Task Rotate_OtherInsertFailure_Propagates()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 0,
            rowFor: _ => null,
            throwOn: command => command.CommandText.Contains("INSERT", StringComparison.Ordinal)
                ? SqlExceptions.WithNumber(547)
                : null);

        var act = () => new TwoFactorStateStore(db).TryStorePendingSecretAsync(Guid.NewGuid(), "v2:new", CancellationToken.None);

        await act.Should().ThrowAsync<Microsoft.Data.SqlClient.SqlException>();
    }

    // ── S08: the session upgrades, the factor read, the step-up ─────────────

    private static readonly Guid StepUpSession = Guid.NewGuid();

    private static Task<LoginCommitOutcome> StepUp(
        TwoFactorStateStore store, Guid userId, SecondFactorProof proof, string? idpHash = "idp-hash") =>
        store.TryCommitStepUpAsync(
            userId, proof,
            new SessionUpgrade(StepUpSession, idpHash is null ? null : FakeCredentialHasher.CandidatesOf(CredentialPurpose.IdpSession, idpHash), AuthenticationMethods.From(proof.Method)), CancellationToken.None);

    [Fact]
    public async Task HasEnabledFactor_ReadsTheEnabledRow_NeverTheAccountFlag()
    {
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1, scalarFor: _ => true);

        (await new TwoFactorStateStore(db).HasEnabledFactorAsync(userId, CancellationToken.None)).Should().BeTrue();

        Sql(db.Commands.Should().ContainSingle().Subject).Should().Be(ExpectedHasEnabledFactor);
        db.LastCommand!.Parameters["UserId"].Should().Be(userId);
        db.LastCommand.CommandText.Should().NotContain("Users", "the account flag can disagree with the row");
    }

    // ── A proof inside a session, with no new sign-in ──

    private const string ExpectedSessionProofStamp =
        "UPDATE dbo.UserSessions SET AuthMethods = ISNULL(AuthMethods, 0) | @Method, "
        + "LastProofAt = @Now, LastProofMethods = @Method "
        + "WHERE Id = @SessionId AND UserId = @UserId AND EndedAt IS NULL";

    // The API's clock, not the database's (REVIEW-FIXES 152 F30): the guard reads the stamp beside
    // the access token's iat, which the API writes.
    private static readonly DateTime ProvedAt = new(2026, 11, 10, 12, 0, 7, 123, DateTimeKind.Utc);

    private static SessionUpgrade Upgrade(AuthenticationMethods methods) =>
        new(StepUpSession, FakeCredentialHasher.CandidatesOf(CredentialPurpose.IdpSession, "idp-hash"), methods);

    private static bool ReadsWhetherAFactorStands(RecordedCommand command) =>
        command.CommandText.Contains("[EmailCodeEnabledAt] IS NOT NULL THEN 1", StringComparison.Ordinal);

    [Fact]
    public async Task SessionProof_APassword_StampsTheSession_AndItsSsoSession_InOneTransaction()
    {
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1, rowFor: IdpLinkDoubles.Row);

        var outcome = await new TwoFactorStateStore(db).TryCommitSessionProofAsync(
            userId, new SessionProofCommit(Upgrade(AuthenticationMethods.Password), ProvedAt), CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.Committed);
        db.Commands.Should().HaveCount(3);
        db.Commands.Should().OnlyContain(command => command.InTransaction);
        Sql(db.Commands[0]).Should().Be(ExpectedSessionProofStamp, "only the caller's own live row, stamped with this proof alone");
        db.Commands[0].Parameters["SessionId"].Should().Be(StepUpSession);
        db.Commands[0].Parameters["UserId"].Should().Be(userId);
        db.Commands[0].Parameters["Method"].Should().Be(AuthenticationMethods.Password.Value);
        // F30: stamped by the API's clock, exactly: a DATETIME parameter would round it to a 300th
        // of a second. Deliberate break, verified red: the statement back on SYSUTCDATETIME().
        db.Commands[0].Parameters["Now"].Should().Be(ProvedAt);
        db.Commands[0].ParameterTypes["Now"].Should().Be(System.Data.DbType.DateTime2);
        Sql(db.Commands[1]).Should().Be(ExpectedLinkedIdpSessions);
        Sql(db.Commands[2]).Should().Be(ExpectedIdpSessionUpgrade);
        db.LastTransaction!.Committed.Should().BeTrue();
    }

    [Fact]
    public async Task SessionProof_TheAuthenticator_ClaimsTheStep_BeforeTheSession()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var outcome = await new TwoFactorStateStore(db).TryCommitSessionProofAsync(
            Guid.NewGuid(),
            new SessionProofCommit(
                Upgrade(AuthenticationMethods.Password.With(AuthenticationMethods.Totp)), ProvedAt,
                secondFactor: SecondFactorProof.Totp(Step)),
            CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.Committed);
        ClaimsTheStep(db.Commands[0]).Should().BeTrue("the factor row first, as every transaction takes it");
        Sql(db.Commands[1]).Should().Be(ExpectedSessionProofStamp);
    }

    [Fact]
    public async Task SessionProof_TheFirstEmailedCode_ConsumesItsChallenge_ThenSpendsTheCode_ThenStamps()
    {
        var userId = Guid.NewGuid();
        var challengeId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var outcome = await new TwoFactorStateStore(db).TryCommitSessionProofAsync(
            userId,
            new SessionProofCommit(
                Upgrade(AuthenticationMethods.ForEmailCodeSignIn(accountHasPassword: false)), ProvedAt,
                firstProofCode: new EmailedCodeSpend(challengeId, "codes-seen")),
            CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.Committed);
        db.Commands.Should().OnlyContain(command => command.InTransaction);
        Writes(db.Commands[0], "TwoFactorChallenges").Should().BeTrue();
        db.Commands[0].Parameters["Id"].Should().Be(challengeId);
        db.Commands[0].Parameters["Purpose"].Should().Be((byte)TwoFactorChallengePurpose.Reauthentication, "a row of one purpose never answers another");
        Writes(db.Commands[1], "TwoFactorChallenges").Should().BeTrue();
        db.Commands[1].Parameters["CodesSeen"].Should().Be("codes-seen", "a code a newer send replaced proves nothing");
        Sql(db.Commands[2]).Should().Be(ExpectedSessionProofStamp);
    }

    [Fact]
    public async Task SessionProof_TheEmailedSecondFactor_ConsumesItsOwnChallenge_AndSettlesTheFactor()
    {
        var challengeId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var outcome = await new TwoFactorStateStore(db).TryCommitSessionProofAsync(
            Guid.NewGuid(),
            new SessionProofCommit(
                Upgrade(AuthenticationMethods.Password.With(AuthenticationMethods.EmailCode)), ProvedAt,
                secondFactor: SecondFactorProof.EmailCode(challengeId, "codes-seen")),
            CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.Committed);
        db.Commands[0].Parameters["Purpose"].Should().Be((byte)TwoFactorChallengePurpose.Reauthentication);
        db.Commands.Should().Contain(command => Writes(command, "TwoFactorAuth"), "its count is cleared, as at a sign-in");
        Sql(db.Commands[^2]).Should().Be(ExpectedSessionProofStamp);
    }

    [Fact]
    public async Task SessionProof_ASessionThatEnded_RollsBack_AndSpendsNothing()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            affectedFor: command => Writes(command, "UserSessions") ? 0 : 1);

        var outcome = await new TwoFactorStateStore(db).TryCommitSessionProofAsync(
            Guid.NewGuid(),
            new SessionProofCommit(
                Upgrade(AuthenticationMethods.Password.With(AuthenticationMethods.Totp)), ProvedAt,
                secondFactor: SecondFactorProof.Totp(Step)),
            CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.SessionLost);
        db.LastTransaction!.RolledBack.Should().BeTrue("a code spent for a session that ended would be spent for nothing");
        db.Commands.Should().NotContain(command => Writes(command, "IdpSessions"));
    }

    [Fact]
    public async Task SessionProof_AnEmailedCodeSomeoneElseSpent_RollsBack_AndStampsNothing()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            affectedFor: command => Writes(command, "TwoFactorChallenges") ? 0 : 1);

        var outcome = await new TwoFactorStateStore(db).TryCommitSessionProofAsync(
            Guid.NewGuid(),
            new SessionProofCommit(
                Upgrade(AuthenticationMethods.ForEmailCodeSignIn(accountHasPassword: false)), ProvedAt,
                firstProofCode: new EmailedCodeSpend(Guid.NewGuid(), "codes-seen")),
            CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.ChallengeLost);
        db.LastTransaction!.RolledBack.Should().BeTrue();
        db.Commands.Should().NotContain(command => Writes(command, "UserSessions"));
    }

    [Fact]
    public async Task SessionProof_ARefusedStep_RollsBack_AndIsNamedAfterTheRollback()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => ReadsWhetherAFactorStands(command) ? new { Stands = true } : null,
            affectedFor: StepRefused);

        var outcome = await new TwoFactorStateStore(db).TryCommitSessionProofAsync(
            Guid.NewGuid(),
            new SessionProofCommit(
                Upgrade(AuthenticationMethods.Password.With(AuthenticationMethods.Totp)), ProvedAt,
                secondFactor: SecondFactorProof.Totp(Step)),
            CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.StepReused);
        db.LastTransaction!.RolledBack.Should().BeTrue();
        db.Commands.Should().NotContain(command => Writes(command, "UserSessions"));
    }

    // Review of the window: an emailed code's row is not "enabled", and another proof spending the
    // same recovery code first is no lost factor: the person would read that two-step is off.
    // Deliberate break, verified red: the read of IsEnabled alone.
    [Theory]
    [InlineData(true, LoginCommitOutcome.RecoveryCodesChanged)]
    [InlineData(false, LoginCommitOutcome.FactorLost)]
    public async Task SessionProof_ARecoveryCodeSpentFirst_IsNamedAfterWhatStillStands(bool stands, LoginCommitOutcome expected)
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => ReadsWhetherAFactorStands(command) ? new { Stands = stands } : null,
            affectedFor: command => Writes(command, "TwoFactorAuth") ? 0 : 1);

        var outcome = await new TwoFactorStateStore(db).TryCommitSessionProofAsync(
            Guid.NewGuid(),
            new SessionProofCommit(
                Upgrade(AuthenticationMethods.Password.With(AuthenticationMethods.RecoveryCode)), ProvedAt,
                secondFactor: SecondFactorProof.RecoveryCode("old-codes", "new-codes", qualified: true)),
            CancellationToken.None);

        outcome.Should().Be(expected);
        db.LastTransaction!.RolledBack.Should().BeTrue();
        db.Commands.Should().NotContain(command => Writes(command, "UserSessions"));
    }

    [Fact]
    public void TheProofsColumns_AreNullable_AppendedLast_AndReadApartFromEverySession()
    {
        var root = Auth_API.Tests.Infrastructure.ApiSourceScan.SolutionDirectory();
        var table = File.ReadAllText(Path.Combine(root, "Auth_DB", "dbo", "Tables", "Authentication", "UserSessions.sql"));
        var columns = table[..table.IndexOf("CONSTRAINT [PK_UserSessions]", StringComparison.Ordinal)];

        Regex.IsMatch(columns, @"\[LastProofAt\] DATETIME2 NULL,").Should().BeTrue();
        Regex.IsMatch(columns, @"\[LastProofMethods\] INT NULL,").Should().BeTrue();
        columns.IndexOf("[LastProofAt]", StringComparison.Ordinal).Should().BeGreaterThan(
            columns.IndexOf("[AuthMethods]", StringComparison.Ordinal), "appended last, so the publish is a plain ALTER TABLE ADD");

        // An API reaching a database without them must not fail every session read.
        var repository = File.ReadAllText(Path.Combine(root, "Auth.Infrastructure", "Persistence", "UserSessionRepository.cs"));
        Regex.Matches(repository, @"\[LastProofAt\]").Should().HaveCount(2, "the select and the not-null condition of GetLastProofSql");
        repository.IndexOf("[LastProofAt]", StringComparison.Ordinal).Should().BeGreaterThan(
            repository.IndexOf("internal const string GetLastProofSql", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StepUp_Totp_SettlesTheStep_ThenUpgradesBothSessions_InOneTransaction()
    {
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1, rowFor: IdpLinkDoubles.Row);

        var outcome = await StepUp(new TwoFactorStateStore(db), userId, SecondFactorProof.Totp(Step));

        outcome.Should().Be(LoginCommitOutcome.Committed);
        db.Commands.Should().HaveCount(4);
        db.Commands.Should().OnlyContain(command => command.InTransaction,
            "the factor and the session change together or not at all");
        Writes(db.Commands[0], "TwoFactorAuth").Should().BeTrue("the factor row first, as every lifecycle transaction takes it");
        ClaimsTheStep(db.Commands[0]).Should().BeTrue("the TOTP step claim, the statement sign-in uses");
        Sql(db.Commands[1]).Should().Be(ExpectedUserSessionUpgrade);
        db.Commands[1].Parameters["SessionId"].Should().Be(StepUpSession);
        db.Commands[1].Parameters["UserId"].Should().Be(userId);
        db.Commands[1].Parameters["Method"].Should().Be(AuthenticationMethods.Totp.Value);
        Sql(db.Commands[2]).Should().Be(ExpectedLinkedIdpSessions, "the tokens before the SSO session, the order of every act");
        Sql(db.Commands[3]).Should().Be(ExpectedIdpSessionUpgrade);
        db.Commands[3].Parameters["IdpHashes1"].Should().Be("idp-hash");
        db.LastTransaction!.Committed.Should().BeTrue();
    }

    [Fact]
    public async Task StepUp_UpgradesOnlyTheSsoSessionOfTheCallersOwnSignIn()
    {
        // OI-96: the cookie is not __Host-, so it can name another live SSO session of the
        // same user. The statement also requires the session the caller's own refresh
        // tokens were minted with, bound to the caller's session id: a planted cookie of
        // another session of the user matches nothing, and nothing is upgraded.
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1, rowFor: IdpLinkDoubles.Row);

        await StepUp(new TwoFactorStateStore(db), userId, SecondFactorProof.Totp(Step));

        var linked = db.Commands.Should().ContainSingle(command => Sql(command) == ExpectedLinkedIdpSessions).Subject;
        linked.Parameters["SessionId"].Should().Be(StepUpSession, "the caller's own session, never one the cookie names");
        linked.Parameters["UserId"].Should().Be(userId);
        linked.InTransaction.Should().BeTrue();

        var upgrade = db.Commands.Should().ContainSingle(command => Writes(command, "IdpSessions")).Subject;
        Sql(upgrade).Should().EndWith("AND Id IN (@Linked1)");
        upgrade.Parameters["Linked1"].Should().Be(IdpLinkDoubles.Linked, "what the tokens name, and nothing else");
        upgrade.Parameters["UserId"].Should().Be(userId);
    }

    [Fact]
    public async Task StepUp_ASessionThatNamesNoSsoSession_UpgradesNone_AndStillCommits()
    {
        // The cookie alone proves nothing (OI-96): without a link nothing is written there.
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        (await StepUp(new TwoFactorStateStore(db), Guid.NewGuid(), SecondFactorProof.Totp(Step)))
            .Should().Be(LoginCommitOutcome.Committed);

        db.Commands.Should().ContainSingle(command => Sql(command) == ExpectedLinkedIdpSessions);
        db.Commands.Should().NotContain(command => Writes(command, "IdpSessions"));
        db.LastTransaction!.Committed.Should().BeTrue();
    }

    [Fact]
    public async Task StepUp_RecoveryCode_ReplacesTheSetOnlyWhileUnchanged_AndUpgradesWithRecoveryCode()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var outcome = await StepUp(new TwoFactorStateStore(db), Guid.NewGuid(), SecondFactorProof.RecoveryCode(OldCodes, NewCodes, qualified: true));

        outcome.Should().Be(LoginCommitOutcome.Committed);
        Sql(db.Commands[0]).Should().EndWith(
            "WHERE UserId = @UserId AND (IsEnabled = 1 OR EmailCodeEnabledAt IS NOT NULL) AND RecoveryCodes = @OldCodes");
        db.Commands[0].Parameters["OldCodes"].Should().Be(OldCodes);
        db.Commands[1].Parameters["Method"].Should().Be(AuthenticationMethods.RecoveryCode.Value);
    }

    [Fact]
    public async Task StepUp_SessionEnded_RollsBack_AndSaysSo()
    {
        // The session row must match: a factor settled for a session that ended in
        // the meantime would be a code spent for nothing — and nothing is written.
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            affectedFor: command => Writes(command, "UserSessions") ? 0 : 1);

        var outcome = await StepUp(new TwoFactorStateStore(db), Guid.NewGuid(), SecondFactorProof.Totp(Step));

        outcome.Should().Be(LoginCommitOutcome.SessionLost);
        db.LastTransaction!.RolledBack.Should().BeTrue();
        db.Commands.Should().NotContain(command => Writes(command, "IdpSessions"));
    }

    [Fact]
    public async Task StepUp_SsoSessionMatchesNothing_StillCommits()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: IdpLinkDoubles.Row,
            affectedFor: command => Writes(command, "IdpSessions") ? 0 : 1);

        (await StepUp(new TwoFactorStateStore(db), Guid.NewGuid(), SecondFactorProof.Totp(Step)))
            .Should().Be(LoginCommitOutcome.Committed);
        db.Commands.Should().ContainSingle(command => Writes(command, "IdpSessions"));
        db.LastTransaction!.Committed.Should().BeTrue("the cookie may not reach the API; that never refuses a step-up");
    }

    [Fact]
    public async Task StepUp_ReusedStep_RollsBack_AndIsNamedAfterTheRollback()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => IsTheRead(command) ? new { IsEnabled = true } : null,
            affectedFor: StepRefused);

        var outcome = await StepUp(new TwoFactorStateStore(db), Guid.NewGuid(), SecondFactorProof.Totp(Step));

        outcome.Should().Be(LoginCommitOutcome.StepReused);
        db.Transactions.Should().ContainSingle().Which.RolledBack.Should().BeTrue();
        db.Commands.Should().NotContain(command => Writes(command, "UserSessions"));
        IsTheRead(db.LastCommand!).Should().BeTrue("the reason is read once nothing is held");
        db.LastCommand!.InTransaction.Should().BeFalse();
    }

    [Fact]
    public async Task StepUp_RecoveryCodeSetChanged_IsNamedRecoveryCodesChanged()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => IsTheRead(command) ? new { IsEnabled = true } : null,
            affectedFor: command => Writes(command, "TwoFactorAuth") ? 0 : 1);

        (await StepUp(new TwoFactorStateStore(db), Guid.NewGuid(), SecondFactorProof.RecoveryCode(OldCodes, NewCodes, qualified: true)))
            .Should().Be(LoginCommitOutcome.RecoveryCodesChanged);
    }

    [Fact]
    public async Task StepUp_FactorGone_IsNamedFactorLost()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => IsTheRead(command) ? new { IsEnabled = false } : null,
            affectedFor: StepRefused);

        (await StepUp(new TwoFactorStateStore(db), Guid.NewGuid(), SecondFactorProof.Totp(Step)))
            .Should().Be(LoginCommitOutcome.FactorLost);
    }

    // ── S08 PR B: regenerate (A3g), replace (A3f), the reset, the role-holder read ──

    private const string ExpectedReplaceRecoveryCodes =
        "UPDATE dbo.TwoFactorAuth SET RecoveryCodes = @NewCodes, RecoveryCodesQualified = 1, ModifiedAt = SYSUTCDATETIME() "
        + "WHERE UserId = @UserId AND IsEnabled = 1 AND (RecoveryCodes = @OldCodes OR (RecoveryCodes IS NULL AND @OldCodes IS NULL))";

    private const string ExpectedStorePendingReplacement =
        "UPDATE dbo.TwoFactorAuth SET PendingSecretKey = @PendingSecretKey, PendingSecretCreatedAt = SYSUTCDATETIME(), ModifiedAt = SYSUTCDATETIME() "
        + "WHERE UserId = @UserId AND IsEnabled = 1";

    private const string ExpectedConfirmReplacement =
        "UPDATE dbo.TwoFactorAuth SET SecretKey = PendingSecretKey, PendingSecretKey = NULL, PendingSecretCreatedAt = NULL, "
        + "RecoveryCodes = @RecoveryCodes, RecoveryCodesQualified = 1, LastUsedTimeStep = @Step, FailedAttempts = 0, LockedUntil = NULL, "
        + "LastUsedAt = SYSUTCDATETIME(), ModifiedAt = SYSUTCDATETIME() "
        + "WHERE UserId = @UserId AND IsEnabled = 1 AND PendingSecretKey = @PendingSeen "
        + "AND PendingSecretCreatedAt > DATEADD(MINUTE, -@LifetimeMinutes, SYSUTCDATETIME()) "
        + "AND (RecoveryCodes = @OldCodes OR (RecoveryCodes IS NULL AND @OldCodes IS NULL))";

    private const string ExpectedRemoveFactor = "DELETE FROM dbo.TwoFactorAuth WHERE UserId = @UserId";

    private const string ExpectedClearFlagByAdministrator =
        "UPDATE dbo.Users SET IsTwoFactorEnabled = 0, ModifiedAt = SYSUTCDATETIME(), ModifiedBy = @ResetBy WHERE Id = @UserId";

    private const string ExpectedRoleHolderWithoutFactor =
        "SELECT CAST(CASE WHEN EXISTS ( SELECT 1 FROM dbo.UserRoles ur "
        + "INNER JOIN dbo.Roles r ON r.Id = ur.RoleId "
        + "WHERE ur.RoleId = @RoleId "
        + "AND ur.ApplicationId IS NULL AND r.ApplicationId IS NULL "
        + "AND ur.IsActive = 1 AND r.IsActive = 1 "
        + "AND (ur.ExpiresAt IS NULL OR ur.ExpiresAt > GETUTCDATE()) "
        + "AND NOT EXISTS ( SELECT 1 FROM dbo.TwoFactorAuth WHERE UserId = ur.UserId AND IsEnabled = 1)) "
        + "THEN 1 ELSE 0 END AS BIT)";

    [Fact]
    public async Task Regenerate_Totp_ClaimsTheStep_ThenReplacesTheSetSeen_InOneTransaction()
    {
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var outcome = await new TwoFactorStateStore(db).TryRegenerateCodesAsync(
            userId, SecondFactorProof.Totp(Step), OldCodes, NewCodes, CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.Committed);
        db.Commands.Should().HaveCount(2);
        db.Commands.Should().OnlyContain(command => command.InTransaction);
        ClaimsTheStep(db.Commands[0]).Should().BeTrue("the TOTP claim first");
        Sql(db.Commands[1]).Should().Be(ExpectedReplaceRecoveryCodes);
        db.Commands[1].Parameters["OldCodes"].Should().Be(OldCodes, "a TOTP proof replaces the set as read");
        db.Commands[1].Parameters["NewCodes"].Should().Be(NewCodes);
        db.LastTransaction!.Committed.Should().BeTrue();
    }

    [Fact]
    public async Task Regenerate_RecoveryCode_SpendsIt_ThenReplacesTheSetWithoutIt()
    {
        var withoutTheCode = "[\"h2\",\"h3\"]";
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var outcome = await new TwoFactorStateStore(db).TryRegenerateCodesAsync(
            Guid.NewGuid(), SecondFactorProof.RecoveryCode(OldCodes, withoutTheCode, qualified: true), OldCodes, NewCodes, CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.Committed);
        db.Commands.Should().HaveCount(2);
        db.Commands[0].Parameters["OldCodes"].Should().Be(OldCodes, "A3c spends the code against the set it was checked against");
        db.Commands[1].Parameters["OldCodes"].Should().Be(withoutTheCode,
            "A3g replaces what A3c left: the set the proof produced, never the one read before");
    }

    [Fact]
    public async Task Regenerate_SetChangedFirst_RollsBackTheClaim_AndSaysSo()
    {
        // The claim matched; the set was replaced by a concurrent request (0 rows).
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => IsTheRead(command) ? new { IsEnabled = true } : null,
            affectedFor: command => Sql(command) == ExpectedReplaceRecoveryCodes ? 0 : 1);

        var outcome = await new TwoFactorStateStore(db).TryRegenerateCodesAsync(
            Guid.NewGuid(), SecondFactorProof.Totp(Step), OldCodes, NewCodes, CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.RecoveryCodesChanged);
        db.LastTransaction!.RolledBack.Should().BeTrue("the claim must not stand without the new set");
        db.LastTransaction.Committed.Should().BeFalse();
    }

    [Fact]
    public async Task BeginReplacement_ClaimsTheStep_ThenStoresTheWaitingSecret_InOneTransaction()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var outcome = await new TwoFactorStateStore(db).TryBeginReplacementAsync(
            Guid.NewGuid(), SecondFactorProof.Totp(Step), "v2:new-secret", CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.Committed);
        db.Commands.Should().HaveCount(2);
        db.Commands.Should().OnlyContain(command => command.InTransaction);
        Sql(db.Commands[1]).Should().Be(ExpectedStorePendingReplacement);
        db.Commands[1].Parameters["PendingSecretKey"].Should().Be("v2:new-secret");
        db.LastTransaction!.Committed.Should().BeTrue();
    }

    [Fact]
    public async Task ConfirmReplacement_IsOneStatement_OnTheWaitingSecretAsRead_TimedByTheDatabase()
    {
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var outcome = await new TwoFactorStateStore(db).TryConfirmReplacementAsync(
            userId, "v2:pending-as-read", Step, OldCodes, NewCodes, CancellationToken.None);

        outcome.Should().Be(LoginCommitOutcome.Committed);
        var command = db.Commands.Should().ContainSingle().Subject;
        command.InTransaction.Should().BeFalse("one statement needs no transaction (A4)");
        Sql(command).Should().Be(ExpectedConfirmReplacement);
        command.Parameters["PendingSeen"].Should().Be("v2:pending-as-read");
        command.Parameters["Step"].Should().Be(Step, "the NEW secret's step: the confirming code cannot sign in again");
        command.Parameters["LifetimeMinutes"].Should().Be(TwoFactorAuth.PendingReplacementLifetimeMinutes);
        // Row 104 (b), A3g's predicate: a regeneration that committed first keeps
        // the codes it showed; this confirmation is refused and shows none.
        command.Parameters["OldCodes"].Should().Be(OldCodes);
        Sql(command).Should().EndWith("AND (RecoveryCodes = @OldCodes OR (RecoveryCodes IS NULL AND @OldCodes IS NULL))");
    }

    [Theory]
    [InlineData(true, LoginCommitOutcome.ChallengeLost)]
    [InlineData(false, LoginCommitOutcome.FactorLost)]
    public async Task ConfirmReplacement_NoMatch_IsNamedAfterAReadOfTheFactor(bool factorEnabled, LoginCommitOutcome expected)
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 0,
            rowFor: command => IsTheRead(command) ? new { IsEnabled = factorEnabled } : null);

        var outcome = await new TwoFactorStateStore(db).TryConfirmReplacementAsync(
            Guid.NewGuid(), "v2:pending-as-read", Step, OldCodes, NewCodes, CancellationToken.None);

        outcome.Should().Be(expected);
    }

    [Fact]
    public async Task Reset_RemovesTheRowWhateverItHolds_AndClearsTheFlag_InOneTransaction()
    {
        var userId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        (await new TwoFactorStateStore(db).TryResetAsync(userId, actor, CancellationToken.None)).Should().NotBeNull();

        db.Statements.Should().HaveCount(3);
        db.Commands.Should().OnlyContain(command => command.InTransaction,
            "the factor row, the account flag and the open challenges change together or not at all");
        // S24, OI-220 (3): every open challenge of the account ends with its factor,
        // whatever its purpose — no Purpose condition. Before the factor row: every commit that spends a
        // challenge locks it before the factor row, so the reverse order could deadlock.
        Sql(db.Statements[0]).Should().Be(
            "UPDATE t SET UsedAt = SYSUTCDATETIME() FROM dbo.TwoFactorChallenges t WITH (FORCESEEK) WHERE t.UserId = @UserId AND t.UsedAt IS NULL");
        db.Statements[0].Parameters["UserId"].Should().Be(userId);
        Sql(db.Statements[1]).Should().Be(ExpectedRemoveFactor, "no condition on the row's state: a reset removes it whatever it holds");
        Sql(db.Statements[2]).Should().Be(ExpectedClearFlagByAdministrator);
        db.Statements[2].Parameters["ResetBy"].Should().Be(actor);
        db.Transactions.Should().ContainSingle();
        db.LastTransaction!.Committed.Should().BeTrue();
    }

    [Fact]
    public async Task Reset_WithoutAnAccountRow_RollsBack()
    {
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            affectedFor: command => Writes(command, "Users") ? 0 : 1);

        (await new TwoFactorStateStore(db).TryResetAsync(Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None)).Should().BeNull();

        db.LastTransaction!.RolledBack.Should().BeTrue();
        db.LastTransaction.Committed.Should().BeFalse();
    }

    [Fact]
    public async Task RoleHolderWithoutFactor_IsOneRead_WithThePlatformTokensPredicates()
    {
        var roleId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1, scalarFor: _ => true);

        (await new TwoFactorStateStore(db).HasPlatformRoleHolderWithoutFactorAsync(roleId, countPasskeys: true, CancellationToken.None)).Should().BeTrue();

        Sql(db.Commands.Should().ContainSingle().Subject).Should().Be(ExpectedRoleHolderWithoutFactor);
        db.LastCommand!.Parameters["RoleId"].Should().Be(roleId);
        // The factor test is the very one HasEnabledFactorAsync runs, correlated.
        ExpectedHasEnabledFactor.Should().Contain("SELECT 1 FROM dbo.TwoFactorAuth WHERE UserId = @UserId AND IsEnabled = 1");
        ExpectedRoleHolderWithoutFactor.Should().Contain("SELECT 1 FROM dbo.TwoFactorAuth WHERE UserId = ur.UserId AND IsEnabled = 1");
    }

    [Fact]
    public async Task RoleHolderWithoutFactor_CountsAccountsWaitingForDeletion()
    {
        // F7: a deleted account its owner recovers comes back with its roles, so it
        // is a holder like any other — as in the deployment guide's inventory.
        var db = new RecordingDbConnectionFactory(affectedRows: 1, scalarFor: _ => true);

        await new TwoFactorStateStore(db).HasPlatformRoleHolderWithoutFactorAsync(Guid.NewGuid(), countPasskeys: true, CancellationToken.None);

        Sql(db.Commands.Should().ContainSingle().Subject).Should().NotContain("IsDeleted");
    }

    [Fact]
    public async Task Snapshot_ReadsTheWaitingReplacement()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        await new TwoFactorStateStore(db).GetSnapshotAsync(Guid.NewGuid(), CancellationToken.None);

        db.LastCommand!.CommandText.Should().Contain("[PendingSecretKey], [PendingSecretCreatedAt]");
    }

    // ── X12 PR B: the second factor's hard limit (A2 + ARR-0502) ────────────

    private const string ExpectedReserve =
        "UPDATE dbo.TwoFactorAuth SET FailedAttempts = FailedAttempts + 1, "
        + "LockedUntil = CASE WHEN FailedAttempts + 1 >= @MaxAttempts THEN DATEADD(MINUTE, @LockoutMinutes, SYSUTCDATETIME()) ELSE LockedUntil END, "
        + "ModifiedAt = SYSUTCDATETIME() "
        + "OUTPUT inserted.FailedAttempts, inserted.LockedUntil "
        + "WHERE UserId = @UserId AND (LockedUntil IS NULL OR LockedUntil <= SYSUTCDATETIME()) "
        + "AND (@Hard IS NULL OR FailedAttempts < @Hard)";

    /// <summary>
    /// The cap is a condition of the statement that counts: a count at <c>@Hard</c>
    /// matches nothing, so no request — however many arrive together — is counted or
    /// checked past it, and of a burst at <c>@Hard - 1</c> exactly one is let through
    /// (its OUTPUT count is the transition). Compared whole: an AND turned OR
    /// anywhere fails it. Deliberate break: remove the cap condition.
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(null)]
    public async Task Reserve_StopsAtTheHardLimit_InTheStatementThatCounts(int? hardLimit)
    {
        var userId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: _ => new { FailedAttempts = 42, LockedUntil = (DateTime?)null });

        var reserved = await new TwoFactorStateStore(db).TryReserveAttemptAsync(userId, hardLimit, CancellationToken.None);

        reserved.Should().Be(42, "the OUTPUT count is what the caller reads the transition from");
        var command = db.Commands.Should().ContainSingle("the count and both locks move in one statement").Subject;
        Sql(command).Should().Be(ExpectedReserve);
        command.InTransaction.Should().BeFalse("one statement: its affected row is the decision");
        command.Parameters["UserId"].Should().Be(userId);
        command.Parameters["Hard"].Should().Be(hardLimit, "null is the Legacy mode, which caps nothing");
        command.Parameters["MaxAttempts"].Should().Be(TwoFactorAuth.MaxFailedAttempts);
        command.Parameters["LockoutMinutes"].Should().Be(TwoFactorAuth.LockoutMinutes);
    }

    /// <remarks>
    /// The mapping only: the fake connection returns no row whatever the statement
    /// says, so the cap itself is proved by <c>ExpectedReserve</c> above and, on
    /// SQL Server, by the race on LocalDB in the PR.
    /// </remarks>
    [Fact]
    public async Task Reserve_WhenTheStatementTouchesNoRow_HandsBackNoCount()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0, rowFor: _ => null);

        var reserved = await new TwoFactorStateStore(db).TryReserveAttemptAsync(Guid.NewGuid(), 100, CancellationToken.None);

        reserved.Should().BeNull("a refused reservation hands back no count");
    }

    [Fact]
    public async Task Snapshot_ReadsWhenTheRowLastChanged_ForTheAdministratorsGate()
    {
        var modifiedAt = new DateTime(2026, 10, 12, 9, 14, 0, DateTimeKind.Utc);
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: _ => new
            {
                UserId = Guid.NewGuid(),
                SecretKey = "v2:ciphertext",
                RecoveryCodes = (string?)null,
                IsEnabled = true,
                FailedAttempts = 100,
                LockedUntil = (DateTime?)null,
                ModifiedAt = (DateTime?)modifiedAt,
            });

        var snapshot = await new TwoFactorStateStore(db).GetSnapshotAsync(Guid.NewGuid(), CancellationToken.None);

        db.LastCommand!.CommandText.Should().Contain("[PendingSecretCreatedAt], [ModifiedAt]");
        snapshot!.ModifiedAt.Should().Be(modifiedAt);
    }
}
