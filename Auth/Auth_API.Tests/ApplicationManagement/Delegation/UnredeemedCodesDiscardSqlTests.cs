using System.Text.RegularExpressions;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.ApplicationManagement.Delegation;

/// <summary>
/// REVIEW 191 F1: a new resource address discards the application's sign-in codes not redeemed
/// yet, and only those. A redeemed row stays, so a replayed code is still recognised as a replay
/// and revokes what it minted. The statement as the repository sends it.
/// </summary>
public class UnredeemedCodesDiscardSqlTests
{
    private static string Collapse(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

    [Fact]
    public async Task DeleteUnredeemedForApplication_DeletesThatApplicationsUnredeemedCodesOnly()
    {
        var applicationId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 4);

        var deleted = await new AuthorizationCodeRepository(db)
            .DeleteUnredeemedForApplicationAsync(applicationId, CancellationToken.None);

        deleted.Should().Be(4, "the count goes to the log line");
        db.Commands.Should().ContainSingle();
        Collapse(db.LastCommand!.CommandText).Should().Be(
            "DELETE FROM [dbo].[AuthorizationCodes] WHERE [ApplicationId] = @ApplicationId AND [ConsumedAt] IS NULL");
        db.LastCommand.Parameters["ApplicationId"].Should().Be(applicationId);
    }
}
