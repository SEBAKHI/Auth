using System.Text.RegularExpressions;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// Pins the shape of OI-155 PR B2's schema change: <c>Applications.BackchannelLogoutUri</c>, published
/// BEFORE the API that reads it (every application read selects it). Appended last and nullable with
/// no default, so the DACPAC publish is a plain <c>ALTER TABLE … ADD</c>; an API built before it
/// names its columns and never reads it (TB2-9), and a row without it is an application that is told
/// nothing.
/// </summary>
public class BackchannelLogoutSchemaTests
{
    private static string TableSource() =>
        File.ReadAllText(Directory.GetFiles(
                Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables"),
                "Applications.sql",
                SearchOption.AllDirectories)
            .Should().ContainSingle().Subject);

    [Fact]
    public void TheColumn_IsLast_AfterTheLogoHeight_AndNullableWithoutADefault()
    {
        var columns = OrganizationCreationSchemaTests.DeclaredColumns(TableSource(), "Applications");

        // Only later batches follow it: the resource address (ResourceUriSchemaTests), and the default
        // role for new members (DefaultMemberRoleSchemaTests), and the panel of the application's
        // sign-in pages (ApplicationLoginPanelTests).
        columns.Should().HaveCountGreaterThan(6);
        columns.Select(c => c.Name).TakeLast(7).Should().Equal(["LogoHeightPx", "BackchannelLogoutUri", "ResourceUri", "DefaultMemberRoleId", "LoginPanelShown", "LoginPlatformLogoShown", "FaviconUrl"],
            "it is appended, so the publish does not rebuild the table");
        columns.Single(c => c.Name == "BackchannelLogoutUri").Definition.Should().MatchRegex(@"^NVARCHAR\(500\)\s+NULL$");
    }

    [Fact]
    public void EveryApplicationRead_NamesItsColumns_SoAnOlderApiNeverMeetsTheNewOne()
    {
        // TB2-9: an API from before this change selects named columns, never *, so the new column
        // is invisible to it; this one reads it in every SELECT of the repository.
        var repository = File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth.Infrastructure", "Persistence", "ApplicationRepository.cs"));

        repository.Should().NotContain("SELECT *");
        repository.Should().Contain("[BackchannelLogoutUri]");
    }

    [Fact]
    public void TheUserWideRevocation_ReturnsItsCountFirst_AndTheSessionsItEndedSecond()
    {
        // D-B2-4 (a): the procedure's count keeps its place and its meaning, so the API before this
        // change (which reads the first value only) reads it as before; this one reads the sessions
        // only when the second result is there, so it also runs against the procedure before it.
        var procedure = File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "StoredProcedures", "Authentication", "sp_RevokeAllUserTokens.sql"));
        var repository = File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth.Infrastructure", "Persistence", "RefreshTokenRepository.cs"));

        Regex.Matches(procedure, @"^\s*SELECT\b[^\r\n]*", RegexOptions.Multiline)
            .Select(match => match.Value.Trim())
            .Should().Equal(
                ["SELECT COUNT(*) AS [RevokedTokenCount]", "SELECT [SessionId], [ApplicationId]", "SELECT [SessionId], [ApplicationId]"],
                "the count, then the sessions of the revoked tokens and of the ended rows");
        procedure.Should().MatchRegex(@"\bUNION\b", "a session found from its token and its row comes back once");
        Regex.Matches(procedure, @"\[ExpiresAt\]\s*>\s*@Now").Should().HaveCount(3,
            "the count and both halves of the sessions leave out what had already expired");
        repository.Should().Contain("ReadSingleAsync<int>()").And.Contain("results.IsConsumed");
    }
}
