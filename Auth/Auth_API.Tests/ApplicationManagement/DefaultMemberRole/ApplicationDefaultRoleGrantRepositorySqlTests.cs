using System.Text.RegularExpressions;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.ApplicationManagement.DefaultMemberRole;

/// <summary>
/// OI-293 P3, D3: the grant row and the role, as the repository sends them. One batch, one
/// serializable transaction: the row is taken under an update range lock and inserted only when
/// absent; the role is written only after that insert, and only when the person holds no active
/// assignment of it. The recording connection controls only what comes back.
/// </summary>
public class ApplicationDefaultRoleGrantRepositorySqlTests
{
    private static readonly Guid Application = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Role = Guid.NewGuid();

    private static string Collapse(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

    private static readonly string Batch = Collapse(ApplicationDefaultRoleGrantRepository.GrantOnce);

    private static int At(string fragment)
    {
        var index = Batch.IndexOf(fragment, StringComparison.Ordinal);
        index.Should().BeGreaterThanOrEqualTo(0, $"the batch must contain: {fragment}");
        return index;
    }

    [Fact]
    public void TheBatch_IsOneSerializableTransaction_ThatRollsBackAndRethrowsOnAnyFault()
    {
        Batch.Should().StartWith("SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRANSACTION;");
        Regex.Matches(Batch, "BEGIN TRANSACTION").Count.Should().Be(1);
        Regex.Matches(Batch, "COMMIT TRANSACTION").Count.Should().Be(1);
        Batch.Should().Contain("BEGIN CATCH IF XACT_STATE() <> 0 ROLLBACK TRANSACTION; THROW; END CATCH;");
    }

    [Fact]
    public void TheGrantRow_IsReadUnderAnUpdateRangeLock_AndInsertedOnlyWhenAbsent()
    {
        var check = At("IF NOT EXISTS ( SELECT 1 FROM [dbo].[ApplicationDefaultRoleGrants] WITH (UPDLOCK, HOLDLOCK) "
                       + "WHERE [ApplicationId] = @ApplicationId AND [UserId] = @UserId) BEGIN");
        var insert = At("INSERT INTO [dbo].[ApplicationDefaultRoleGrants] ([ApplicationId], [UserId], [RoleId], [GrantedAt]) "
                        + "VALUES (@ApplicationId, @UserId, @RoleId, @Now);");

        insert.Should().BeGreaterThan(check);
        Batch.Should().Contain("DECLARE @Now DATETIME2 = SYSUTCDATETIME();", "the server's time, as DATETIME2: no 3 ms rounding");
        Batch.Should().NotContain("DELETE", "the grant never deletes a row: once is once");
    }

    [Fact]
    public void TheRole_IsWrittenOnlyAfterTheRowWasInserted_AndOnlyWithoutAnActiveAssignment()
    {
        var rowInsert = At("INSERT INTO [dbo].[ApplicationDefaultRoleGrants]");
        var heldCheck = At("IF EXISTS ( SELECT 1 FROM [dbo].[UserRoles] WITH (UPDLOCK, HOLDLOCK) WHERE [UserId] = @UserId "
                           + "AND [RoleId] = @RoleId AND ([ApplicationId] = @ApplicationId OR [ApplicationId] IS NULL) "
                           + "AND [IsActive] = 1 AND ([ExpiresAt] IS NULL OR [ExpiresAt] > GETUTCDATE())) BEGIN SET @Outcome = @AlreadyHeld; END");
        var reactivate = At("UPDATE [dbo].[UserRoles] WITH (UPDLOCK, HOLDLOCK) SET [AssignedAt] = @Now, [AssignedBy] = @AssignedBy, "
                            + "[ExpiresAt] = NULL, [IsActive] = 1 WHERE [UserId] = @UserId AND [RoleId] = @RoleId AND [ApplicationId] = @ApplicationId;");
        var insertRole = At("IF @@ROWCOUNT = 0 BEGIN INSERT INTO [dbo].[UserRoles] ( [UserId], [RoleId], [ApplicationId], [AssignedAt], "
                            + "[AssignedBy], [ExpiresAt], [IsActive] ) VALUES ( @UserId, @RoleId, @ApplicationId, @Now, @AssignedBy, NULL, 1 ); END;");
        var given = At("SET @Outcome = @Given;");
        var endOfInsertedBranch = At("END; END; COMMIT TRANSACTION;");

        heldCheck.Should().BeGreaterThan(rowInsert, "an existing grant row skips the role altogether");
        reactivate.Should().BeGreaterThan(heldCheck);
        insertRole.Should().BeGreaterThan(reactivate);
        given.Should().BeGreaterThan(insertRole);
        endOfInsertedBranch.Should().BeGreaterThan(given, "every role write sits inside the branch that inserted the row");
    }

    [Fact]
    public void TheRoleBlock_SitsInTheBranchThatInsertedTheRow_NotInAnElseOfIt()
    {
        // Review F2: the order of fragments alone also fits a batch that closes the row's branch
        // after its insert and puts the role block in an ELSE: every first entry would then write
        // the row and no role, and the row would stop every later attempt. Nothing else pins it:
        // the granter tests mock this repository, and no database test runs the batch.
        At("VALUES (@ApplicationId, @UserId, @RoleId, @Now); IF EXISTS ( SELECT 1 FROM [dbo].[UserRoles]");
        Regex.Matches(Batch, @"\bELSE\b").Count.Should().Be(1, "the one ELSE is the role check's: held, or write the role");
    }

    [Fact]
    public void TheRole_IsAlwaysScopedToTheApplication_NeverToThePlatform()
    {
        Regex.Matches(Batch, @"INSERT INTO \[dbo\]\.\[UserRoles\]").Count.Should().Be(1);
        Batch.Should().Contain("VALUES ( @UserId, @RoleId, @ApplicationId, @Now, @AssignedBy, NULL, 1 )");
        Batch.Should().Contain("WHERE [UserId] = @UserId AND [RoleId] = @RoleId AND [ApplicationId] = @ApplicationId;",
            "the re-activated row is the one scoped to the application");
    }

    [Fact]
    public void TheBatch_AnswersOneOfTheThreeOutcomes_AfterItsCommit()
    {
        var start = At("DECLARE @Outcome INT = @AlreadyGranted;");
        var commit = At("COMMIT TRANSACTION; SELECT @Outcome;");

        commit.Should().BeGreaterThan(start);
        ((int)DefaultMemberRoleGrantOutcome.AlreadyGranted).Should().Be(1);
        ((int)DefaultMemberRoleGrantOutcome.Given).Should().Be(2);
        ((int)DefaultMemberRoleGrantOutcome.AlreadyHeld).Should().Be(3);
    }

    [Theory]
    [InlineData(1, DefaultMemberRoleGrantOutcome.AlreadyGranted)]
    [InlineData(2, DefaultMemberRoleGrantOutcome.Given)]
    [InlineData(3, DefaultMemberRoleGrantOutcome.AlreadyHeld)]
    public async Task GrantOnce_SendsTheIdsAndTheOutcomeNumbers_AndReadsTheAnswer(int answer, DefaultMemberRoleGrantOutcome expected)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: answer);

        var outcome = await new ApplicationDefaultRoleGrantRepository(db)
            .GrantOnceAsync(Application, User, Role, WellKnownUserIds.System, CancellationToken.None);

        outcome.Should().Be(expected);
        db.Commands.Should().ContainSingle("one batch, one round trip");
        var command = db.LastCommand!;
        command.CommandText.Should().Be(ApplicationDefaultRoleGrantRepository.GrantOnce);
        command.Parameters["ApplicationId"].Should().Be(Application);
        command.Parameters["UserId"].Should().Be(User);
        command.Parameters["RoleId"].Should().Be(Role);
        command.Parameters["AssignedBy"].Should().Be(WellKnownUserIds.System);
        command.Parameters["AlreadyGranted"].Should().Be(1);
        command.Parameters["Given"].Should().Be(2);
        command.Parameters["AlreadyHeld"].Should().Be(3);
        db.Transactions.Should().BeEmpty("the batch holds its own transaction: no connection-level one is opened");
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task Exists_ReadsTheRowByItsPrimaryKey(int answer, bool exists)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: answer);

        (await new ApplicationDefaultRoleGrantRepository(db).ExistsAsync(Application, User, CancellationToken.None)).Should().Be(exists);

        Collapse(db.LastCommand!.CommandText).Should().Be(
            "SELECT CASE WHEN EXISTS ( SELECT 1 FROM [dbo].[ApplicationDefaultRoleGrants] "
            + "WHERE [ApplicationId] = @ApplicationId AND [UserId] = @UserId) THEN 1 ELSE 0 END");
        db.LastCommand.Parameters["ApplicationId"].Should().Be(Application);
        db.LastCommand.Parameters["UserId"].Should().Be(User);
    }
}
