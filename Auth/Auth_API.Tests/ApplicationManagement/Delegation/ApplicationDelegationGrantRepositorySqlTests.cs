using System.Data;
using System.Text.RegularExpressions;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.ApplicationManagement.Delegation;

/// <summary>
/// OI-293 Part 2: the delegation pairs' SQL, as the repository sends it, and the table it runs on.
/// The recording connection controls only what comes back; the statements and parameters are
/// Dapper's own.
/// </summary>
public class ApplicationDelegationGrantRepositorySqlTests
{
    private static readonly Guid Target = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    private static string Collapse(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

    // --- the actor rule, stated once ---

    [Fact]
    public void TheActorRule_IsActiveNotDeletedAndAnUnrevokedDelegationKey()
    {
        Collapse(ApplicationDelegationGrantRepository.ActorPredicate).Should().Be(
            "a.[IsActive] = 1 AND a.[IsDeleted] = 0 AND EXISTS ( SELECT 1 FROM [dbo].[ApplicationMachineKeys] k "
            + "WHERE k.[ApplicationId] = a.[Id] AND k.[RevokedAt] IS NULL AND k.[Purpose] = @DelegationPurpose)");
        ApplicationDelegationGrantRepository.ListActors.Should().Contain(ApplicationDelegationGrantRepository.ActorPredicate);
        ApplicationDelegationGrantRepository.FindActorCode.Should().Contain(ApplicationDelegationGrantRepository.ActorPredicate);
    }

    [Fact]
    public async Task ListActors_SendsTheTarget_AndTheDelegationPurposeNumber()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0, rowFor: _ => new
        {
            ApplicationId = Actor, Code = "ASSISTANT", Name = "Assistant", IsOpen = true, IsActor = false
        });

        var rows = await new ApplicationDelegationGrantRepository(db).ListActorsAsync(Target, CancellationToken.None);

        db.LastCommand!.Parameters["TargetApplicationId"].Should().Be(Target);
        db.LastCommand.Parameters["DelegationPurpose"].Should().Be((byte)MachineKeyPurpose.Delegation);
        ((byte)MachineKeyPurpose.Delegation).Should().Be(3);
        rows.Should().ContainSingle().Which.Should().Be(new Auth.Domain.ReadModels.Access.DelegationActorRow
        {
            ApplicationId = Actor, Code = "ASSISTANT", Name = "Assistant", IsOpen = true, IsActor = false
        });
    }

    [Fact]
    public void ListActors_NeverListsTheTarget_AndKeepsEveryOpenRow_ActorOrNot()
    {
        var sql = Collapse(ApplicationDelegationGrantRepository.ListActors);

        sql.Should().Contain("LEFT JOIN [dbo].[ApplicationDelegationGrants] g ON g.[TargetApplicationId] = @TargetApplicationId AND g.[ActorApplicationId] = a.[Id]");
        sql.Should().Contain("WHERE a.[Id] <> @TargetApplicationId AND (g.[ActorApplicationId] IS NOT NULL OR (");
        sql.Should().Contain("CAST(CASE WHEN g.[ActorApplicationId] IS NULL THEN 0 ELSE 1 END AS BIT) AS [IsOpen]");
        sql.Should().EndWith("ORDER BY a.[Name], a.[Id]");
    }

    [Fact]
    public async Task FindActorCode_AsksForOneApplication_UnderTheActorRule()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0, rowFor: _ => new { Code = "ASSISTANT" });

        var code = await new ApplicationDelegationGrantRepository(db).FindActorCodeAsync(Actor, CancellationToken.None);

        code.Should().Be("ASSISTANT");
        db.LastCommand!.Parameters["ActorApplicationId"].Should().Be(Actor);
        db.LastCommand.Parameters["DelegationPurpose"].Should().Be((byte)3);
        Collapse(db.LastCommand.CommandText).Should().StartWith("SELECT a.[Code] FROM [dbo].[Applications] a WHERE a.[Id] = @ActorApplicationId AND a.[IsActive] = 1");
    }

    [Fact]
    public async Task FindActorCode_WithNoRow_IsNull()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0);

        (await new ApplicationDelegationGrantRepository(db).FindActorCodeAsync(Actor, CancellationToken.None)).Should().BeNull();
    }

    // --- writes ---

    [Fact]
    public async Task TryAdd_WritesEveryColumn_WithCreatedAtAsDatetime2()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var admin = Guid.NewGuid();
        var grant = ApplicationDelegationGrant.Create(Target, Actor, admin, new DateTime(2026, 12, 2, 10, 0, 0, 123, DateTimeKind.Utc).AddTicks(4567)).Value;

        var added = await new ApplicationDelegationGrantRepository(db).TryAddAsync(grant, CancellationToken.None);

        added.Should().BeTrue();
        var command = db.LastCommand!;
        command.Parameters["TargetApplicationId"].Should().Be(Target);
        command.Parameters["ActorApplicationId"].Should().Be(Actor);
        command.Parameters["CreatedAt"].Should().Be(grant.CreatedAt);
        command.Parameters["CreatedBy"].Should().Be(admin);
        command.ParameterTypes["CreatedAt"].Should().Be(DbType.DateTime2, "Dapper's default DATETIME rounds to about 3 ms");
        Collapse(command.CommandText).Should().Contain(
            "INSERT INTO [dbo].[ApplicationDelegationGrants] ([TargetApplicationId], [ActorApplicationId], [CreatedAt], [CreatedBy], [RequestsPerMinutePerPerson])");
        Collapse(command.CommandText).Should().Contain("WHERE NOT EXISTS ( SELECT 1 FROM [dbo].[ApplicationDelegationGrants] WITH (UPDLOCK, HOLDLOCK)");
    }

    [Fact]
    public async Task TryAdd_OfAnOpenPair_WritesNothing_AndSaysSo()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0);

        (await new ApplicationDelegationGrantRepository(db).TryAddAsync(
            ApplicationDelegationGrant.Create(Target, Actor, null, DateTime.UtcNow).Value, CancellationToken.None)).Should().BeFalse();
    }

    [Theory]
    [InlineData(2601)]
    [InlineData(2627)]
    public async Task TryAdd_LosingToAConcurrentOpening_IsNotAnError(int number)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, throwOn: _ => SqlExceptions.WithNumber(number));

        (await new ApplicationDelegationGrantRepository(db).TryAddAsync(
            ApplicationDelegationGrant.Create(Target, Actor, null, DateTime.UtcNow).Value, CancellationToken.None)).Should().BeFalse();
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task TryRemove_DeletesThePair_WhateverItsActor(int affected, bool removed)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: affected);

        (await new ApplicationDelegationGrantRepository(db).TryRemoveAsync(Target, Actor, CancellationToken.None)).Should().Be(removed);

        Collapse(db.LastCommand!.CommandText).Should().Be(
            "DELETE FROM [dbo].[ApplicationDelegationGrants] WHERE [TargetApplicationId] = @TargetApplicationId AND [ActorApplicationId] = @ActorApplicationId");
        db.LastCommand.Parameters["TargetApplicationId"].Should().Be(Target);
        db.LastCommand.Parameters["ActorApplicationId"].Should().Be(Actor);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task Exists_AsksForThePair(int answer, bool exists)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: answer);

        (await new ApplicationDelegationGrantRepository(db).ExistsAsync(Target, Actor, CancellationToken.None)).Should().Be(exists);
        db.LastCommand!.Parameters["TargetApplicationId"].Should().Be(Target);
        db.LastCommand.Parameters["ActorApplicationId"].Should().Be(Actor);
    }

    // --- the table ---

    /// <summary>The table script without its comment lines, which name what the table does not have.</summary>
    private static string TableScript() => string.Join(' ', File.ReadAllLines(
            ApiSourceScan.DatabaseScripts().Single(path => path.EndsWith("ApplicationDelegationGrants.sql", StringComparison.Ordinal)))
        .Where(line => !line.TrimStart().StartsWith("--", StringComparison.Ordinal)));

    [Fact]
    public void TheTable_HasTheFourColumns_ACompositeKey_AndTwoNamedForeignKeysWithoutCascade()
    {
        var sql = Collapse(TableScript());

        sql.Should().Contain("[TargetApplicationId] UNIQUEIDENTIFIER NOT NULL");
        sql.Should().Contain("[ActorApplicationId] UNIQUEIDENTIFIER NOT NULL");
        sql.Should().Contain("[CreatedAt] DATETIME2 NOT NULL");
        sql.Should().Contain("[CreatedBy] UNIQUEIDENTIFIER NULL");
        sql.Should().Contain("CONSTRAINT [PK_ApplicationDelegationGrants] PRIMARY KEY CLUSTERED ([TargetApplicationId], [ActorApplicationId])");
        sql.Should().Contain("CONSTRAINT [FK_ApplicationDelegationGrants_Target] FOREIGN KEY ([TargetApplicationId]) REFERENCES [dbo].[Applications]([Id])");
        sql.Should().Contain("CONSTRAINT [FK_ApplicationDelegationGrants_Actor] FOREIGN KEY ([ActorApplicationId]) REFERENCES [dbo].[Applications]([Id])");
        sql.Should().NotContain("CASCADE");
        sql.Should().NotContain("CHECK");
        sql.Should().NotContain("DEFAULT", "no unnamed default: every constraint is named, and there is none to name");
    }

    [Fact]
    public void TheTable_IsInTheDatabaseProject()
    {
        var project = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "Auth_DB.sqlproj"));

        project.Should().Contain(@"<Build Include=""dbo\Tables\Core\ApplicationDelegationGrants.sql"" />");
    }
}
