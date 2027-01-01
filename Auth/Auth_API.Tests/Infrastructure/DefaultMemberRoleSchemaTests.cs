using System.Text.RegularExpressions;
using Auth_API.Common.HealthChecks;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// Pins the shape of OI-293 P3's schema change (T8): one column on <c>Applications</c> and one new
/// table, published BEFORE the API that reads them. The column is appended last, nullable, with no
/// default and no foreign key, so the DACPAC publish is a plain <c>ALTER TABLE … ADD</c> and a
/// role's hard delete is never blocked; the table has its key and two foreign keys and nothing on
/// the role it records.
/// </summary>
public class DefaultMemberRoleSchemaTests
{
    private static string TableSource(string table) =>
        File.ReadAllText(Directory.GetFiles(
                Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables"),
                $"{table}.sql",
                SearchOption.AllDirectories)
            .Should().ContainSingle().Subject);

    private static string WithoutComments(string source) =>
        string.Join('\n', source.Split('\n').Select(OrganizationCreationSchemaTests.StripLineComment));

    private static string Collapse(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

    [Fact]
    public void TheColumn_IsLast_AfterTheResourceAddress_AndANullableIdWithoutADefault()
    {
        var columns = OrganizationCreationSchemaTests.DeclaredColumns(TableSource("Applications"));

        // Only a later batch follows it: the panel of the application's sign-in pages
        // (ApplicationLoginPanelTests).
        columns.Should().HaveCountGreaterThan(4);
        columns.Select(c => c.Name).TakeLast(5).Should().Equal(["ResourceUri", "DefaultMemberRoleId", "LoginPanelShown", "LoginPlatformLogoShown", "FaviconUrl"],
            "it is appended, so the publish does not rebuild the table");
        columns.Single(c => c.Name == "DefaultMemberRoleId").Definition.Should().MatchRegex(@"^UNIQUEIDENTIFIER\s+NULL$",
            "no NOT NULL existing rows could not satisfy, and no DEFAULT whose constraint a later publish must name");
    }

    [Fact]
    public void TheColumn_IsNamedNowhereElseInTheSchema_NoForeignKeyIndexOrCheck()
    {
        var mentions = ApiSourceScan.DatabaseScripts()
            .Sum(file => Regex.Matches(
                WithoutComments(File.ReadAllText(file)),
                @"(?<![\w@])DefaultMemberRoleId(?!\w)").Count);

        mentions.Should().Be(1, "a role is hard-deleted, and a key would turn that delete into an error; the role is re-checked at every use instead");
    }

    [Fact]
    public void TheTable_HasItsFourColumns_ACompositeKey_AndTwoNamedForeignKeys_NoneOnTheRole()
    {
        var sql = Collapse(WithoutComments(TableSource("ApplicationDefaultRoleGrants")));

        sql.Should().Contain("CREATE TABLE [dbo].[ApplicationDefaultRoleGrants]");
        sql.Should().Contain("[ApplicationId] UNIQUEIDENTIFIER NOT NULL");
        sql.Should().Contain("[UserId] UNIQUEIDENTIFIER NOT NULL");
        sql.Should().Contain("[RoleId] UNIQUEIDENTIFIER NOT NULL");
        sql.Should().Contain("[GrantedAt] DATETIME2 NOT NULL");
        sql.Should().Contain("CONSTRAINT [PK_ApplicationDefaultRoleGrants] PRIMARY KEY CLUSTERED ([ApplicationId], [UserId])");
        sql.Should().Contain("CONSTRAINT [FK_ApplicationDefaultRoleGrants_Applications] FOREIGN KEY ([ApplicationId]) REFERENCES [dbo].[Applications]([Id])");
        sql.Should().Contain("CONSTRAINT [FK_ApplicationDefaultRoleGrants_Users] FOREIGN KEY ([UserId]) REFERENCES [dbo].[Users]([Id])");
        Regex.Matches(sql, "FOREIGN KEY").Count.Should().Be(2, "roles are hard-deleted: the role granted is kept for the record only");
        sql.Should().NotContain("[Roles]");
        sql.Should().NotContain("CASCADE");
        sql.Should().NotContain("CHECK");
        sql.Should().NotContain("DEFAULT", "no unnamed default: every constraint is named, and there is none to name");
    }

    [Fact]
    public void TheTable_HasOneIndex_OnUserId_ForThePurge()
    {
        // Owner's (b) for deviation 440 (2), review F5: the key leads with ApplicationId, so a
        // person's purge, and the foreign key's check when their Users row goes, would read every row.
        var sql = Collapse(WithoutComments(TableSource("ApplicationDefaultRoleGrants")));

        sql.Should().Contain(
            "CREATE NONCLUSTERED INDEX [IX_ApplicationDefaultRoleGrants_UserId] ON [dbo].[ApplicationDefaultRoleGrants] ([UserId]);");
        Regex.Matches(sql, "CREATE (UNIQUE )?(NON)?CLUSTERED INDEX").Count.Should().Be(1, "the key and this index: nothing more");
    }

    [Fact]
    public void TheTable_IsInTheDatabaseProject()
    {
        var project = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "Auth_DB.sqlproj"));

        project.Should().Contain(@"<Build Include=""dbo\Tables\Core\ApplicationDefaultRoleGrants.sql"" />");
    }

    [Fact]
    public void Readiness_NamesTheColumnAndTheTable_EachOnItsOwn()
    {
        DatabaseReadinessHealthCheck.SchemaExpectations.Should().ContainSingle(expectation =>
            expectation.Sql.Contains("COL_LENGTH('dbo.Applications', 'DefaultMemberRoleId') IS NOT NULL")
            && expectation.Name == "Applications.DefaultMemberRoleId column",
            "every application read selects the column, so an API ahead of its DACPAC fails every sign-in with 'Invalid column name'");
        DatabaseReadinessHealthCheck.SchemaExpectations.Should().ContainSingle(expectation =>
            expectation.Sql.Contains("OBJECT_ID('dbo.ApplicationDefaultRoleGrants', 'U') IS NOT NULL")
            && expectation.Name == "ApplicationDefaultRoleGrants table",
            "both grants read the table at every entry into an application that names a default role");
    }

    [Fact]
    public void EveryApplicationRead_SelectsTheColumn_AndTheWritesStoreIt()
    {
        var repository = File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth.Infrastructure", "Persistence", "ApplicationRepository.cs"));

        var lists = Regex.Matches(repository, @"\[OrganizationCreatorRoleId\], ").Count;
        var reads = Regex.Matches(repository, @"\[OrganizationCreatorRoleId\], \[DefaultMemberRoleId\], ").Count;

        reads.Should().BeGreaterThan(1);
        reads.Should().Be(lists,
            "every application read names the column, and so does the insert (always null at creation: a new application has no role of its own yet)");
        repository.Should().Contain("@OrganizationCreatorRoleId, @DefaultMemberRoleId, @LogoUrlDark");
        repository.Should().Contain("[DefaultMemberRoleId] = @DefaultMemberRoleId,");
        repository.Should().Contain("entity.LoadDefaultMemberRole(DefaultMemberRoleId);");
    }
}
