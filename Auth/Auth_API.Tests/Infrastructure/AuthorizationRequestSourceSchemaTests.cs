using System.Text.RegularExpressions;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// OI-326 PR E, T-E9 in the model: the source columns of <c>LoginAttempts</c> and R1's columns of
/// <c>AuthorizationRequests</c> are appended, nullable and without a default, so the publish adds them in
/// place while the API before them keeps writing rows; and R1's three indexes are there. The publish itself
/// ran on a throwaway LocalDB database, with its DeployReport (see the PR).
/// </summary>
public sealed class AuthorizationRequestSourceSchemaTests
{
    private static string TableSource(string table) =>
        File.ReadAllText(Directory.GetFiles(
                Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables"),
                $"{table}.sql",
                SearchOption.AllDirectories)
            .Should().ContainSingle().Subject);

    [Theory]
    [InlineData("LoginAttempts", "TwoFactorChallengeId", new[] { "SourceKey", "SourceWideKey" })]
    [InlineData("AuthorizationRequests", "Resource", new[] { "SourceKey", "SourceWideKey", "CompletedByUserId" })]
    public void TheColumns_AreLast_AndNullableWithoutADefault(string table, string previousColumn, string[] added)
    {
        var columns = OrganizationCreationSchemaTests.DeclaredColumns(TableSource(table), table);

        columns.Select(c => c.Name).TakeLast(added.Length + 1).Should().Equal([previousColumn, .. added],
            "appended, so the publish does not rebuild the table");
        foreach (var column in added)
        {
            columns.Single(c => c.Name == column).Definition.Should().MatchRegex(
                column == "CompletedByUserId" ? @"^UNIQUEIDENTIFIER\s+NULL$" : @"^NVARCHAR\(64\)\s+NULL$",
                "no NOT NULL that existing rows could not satisfy, and no DEFAULT whose constraint a later publish must name");
        }
    }

    [Theory]
    [InlineData("IX_AuthorizationRequests_SourceKey", @"\[SourceKey\], \[ExpiresAt\]", @"INCLUDE \(\[CompletedByUserId\]\)")]
    [InlineData("IX_AuthorizationRequests_SourceWideKey", @"\[SourceWideKey\], \[ExpiresAt\]", @"INCLUDE \(\[CompletedByUserId\]\)")]
    [InlineData("IX_AuthorizationRequests_CompletedByUserId", @"\[CompletedByUserId\], \[ExpiresAt\]", "")]
    public void R1sIndexes_SeekEachCountByItsKeyAndExpiry(string name, string keys, string include)
    {
        Regex.IsMatch(
                TableSource("AuthorizationRequests"),
                $@"CREATE NONCLUSTERED INDEX \[{name}\]\s+ON \[dbo\]\.\[AuthorizationRequests\] \({keys}\)\s*{include};")
            .Should().BeTrue("{0} seeks the count it serves, a pending count reading no row of the table", name);
    }

    [Fact]
    public void TheSourceOfASignInAttempt_NeedsNoIndexOfItsOwn()
    {
        // Both reads seek IX_LoginAttempts_UserId and filter the source after it, over the few rows one
        // account has in one window.
        TableSource("LoginAttempts").Should().NotContainAny("([SourceKey]", "([SourceWideKey]");
    }
}
