using System.Text.RegularExpressions;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// Pins the shape of OI-293 P1's schema change: <c>Applications.ResourceUri</c> with its filtered
/// unique index, and <c>AuthorizationRequests.Resource</c>, both published BEFORE the API that reads
/// them. Appended last and nullable with no default, so the DACPAC publish is two plain
/// <c>ALTER TABLE … ADD</c> statements and one <c>CREATE UNIQUE INDEX</c>, never a rebuild; an API
/// built before them names its columns and never reads them.
/// </summary>
public class ResourceUriSchemaTests
{
    private static string TableSource(string table) =>
        File.ReadAllText(Directory.GetFiles(
                Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables"),
                $"{table}.sql",
                SearchOption.AllDirectories)
            .Should().ContainSingle().Subject);

    private static string RepositorySource(string file) =>
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth.Infrastructure", "Persistence", file));

    /// <summary>
    /// Columns a LATER batch appended after this one, in their order: the default role for new
    /// members (DefaultMemberRoleSchemaTests) and the panel of the application's sign-in pages
    /// (ApplicationLoginPanelTests), and R1's source and completion (OI-326 PR E,
    /// AuthorizationRequestSourceSchemaTests). Only these may follow it.
    /// </summary>
    private static readonly Dictionary<string, string[]> LaterBatchColumns = new()
    {
        ["Applications"] = ["DefaultMemberRoleId", "LoginPanelShown", "LoginPlatformLogoShown", "FaviconUrl"],
        ["AuthorizationRequests"] = ["SourceKey", "SourceWideKey", "CompletedByUserId"],
    };

    // ResourceUri is compared byte for byte (BIN2), as sign-in matches it (ordinal): under the
    // model's case-insensitive collation the unique index and the save's in-use check would call two
    // addresses that differ only in letter case the same address, which sign-in tells apart.
    // Resource is never compared in SQL, so it keeps the model's collation.
    [Theory]
    [InlineData("Applications", "BackchannelLogoutUri", "ResourceUri", @"^NVARCHAR\(500\)\s+COLLATE\s+Latin1_General_100_BIN2\s+NULL$")]
    [InlineData("AuthorizationRequests", "UiTheme", "Resource", @"^NVARCHAR\(500\)\s+NULL$")]
    public void TheColumn_IsLast_AfterThePreviousBatch_AndNullableWithoutADefault(
        string table, string previousColumn, string column, string definition)
    {
        var columns = OrganizationCreationSchemaTests.DeclaredColumns(TableSource(table), table);

        var later = LaterBatchColumns[table];
        columns.Should().HaveCountGreaterThan(2 + later.Length);
        columns.Select(c => c.Name).TakeLast(2 + later.Length).Should().Equal([previousColumn, column, .. later],
            "it is appended, so the publish does not rebuild the table");
        columns.Single(c => c.Name == column).Definition.Should().MatchRegex(definition,
            "no NOT NULL that existing rows could not satisfy, no DEFAULT whose constraint a later publish must name, " +
            "and the address in the collation its comparison uses");
    }

    [Fact]
    public void TheAddress_IsUniqueAmongTheApplicationsThatHaveOne_DeletedOnesIncluded()
    {
        // D4: one address names one application. Filtered on NULL only, never on IsDeleted: a
        // deleted application keeps its address, as it keeps its code, and the save's own check
        // (IsResourceUriInUseSql) looks at the same rows.
        var index = Regex.Match(
            TableSource("Applications"),
            @"CREATE UNIQUE NONCLUSTERED INDEX \[UX_Applications_ResourceUri\]\s+ON \[dbo\]\.\[Applications\] \(\[ResourceUri\]\)\s+WHERE (?<filter>[^;\r\n]+);");

        index.Success.Should().BeTrue();
        index.Groups["filter"].Value.Trim().Should().Be("[ResourceUri] IS NOT NULL");
    }

    [Fact]
    public void TheSavesCheck_LooksAtTheIndexsRows_AndLetsTheApplicationKeepItsOwn()
    {
        var sql = ApplicationRepository.IsResourceUriInUseSql;

        sql.Should().Contain("[ResourceUri] = @ResourceUri")
            .And.Contain("@ExceptApplicationId IS NULL OR [Id] <> @ExceptApplicationId")
            .And.Contain("EXISTS");
        sql.Should().NotContain("IsDeleted", "the unique index covers deleted applications too");
    }

    [Fact]
    public void EveryApplicationRead_SelectsTheAddress_AndTheWritesStoreIt()
    {
        var repository = RepositorySource("ApplicationRepository.cs");
        var reads = Regex.Matches(repository, @"\[LogoHeightPx\], \[BackchannelLogoutUri\]").Count;

        reads.Should().BeGreaterThan(1);
        Regex.Matches(repository, @"\[LogoHeightPx\], \[BackchannelLogoutUri\], \[ResourceUri\]").Count.Should().Be(reads,
            "every application read (and the insert's column list) names the column, or a sign-in for an " +
            "application with an address would read none and skip the check");
        Regex.Matches(repository, @"@BackchannelLogoutUri, @ResourceUri").Should().ContainSingle("the insert writes it");
        Regex.Matches(repository, @"\[ResourceUri\] = @ResourceUri,").Should().ContainSingle("the update writes it");
        repository.Should().Contain("entity.LoadResourceUri(ResourceUri);");
    }

    [Fact]
    public void ThePendingRequest_StoresAndReadsTheResource()
    {
        AuthorizationRequestRepository.InsertSql.Should().Contain("[UiTheme], [Resource]").And.Contain("@UiTheme, @Resource");
        AuthorizationRequestRepository.GetLiveByHandleHashSql.Should().Contain("[UiTheme], [Resource]");
    }
}
