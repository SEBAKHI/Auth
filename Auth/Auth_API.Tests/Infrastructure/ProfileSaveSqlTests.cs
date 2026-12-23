using System.Text.RegularExpressions;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// OI-114, E8: a profile or a picture saved from an earlier read writes itself alone, so a password changed, or an
/// address confirmed, in between stays as it is.
/// </summary>
/// <remarks>
/// Deliberate breaks, each verified red: the hash, then the confirmation of the address, put back into the statement.
/// </remarks>
public sealed class ProfileSaveSqlTests
{
    [Fact]
    public async Task ASave_WritesTheProfile_AndNothingElseOfTheAccount()
    {
        string[] profile =
        [
            "FirstName", "LastName", "PhoneNumber", "ProfileImageUrl", "PreferredLanguage", "TimeZone", "Theme", "ModifiedAt", "ModifiedBy",
        ];
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        await PasswordActSqlTests.Users(db).UpdateAsync(TestHelpers.CreateUser(), CancellationToken.None);

        var save = db.Statements.Should().ContainSingle().Subject;
        var statement = save.CommandText[..save.CommandText.IndexOf("WHERE", StringComparison.Ordinal)];
        Regex.Matches(statement, @"\[(\w+)\]\s*=").Select(column => column.Groups[1].Value).Should().Equal(profile);
        save.Parameters.Keys.Should().BeEquivalentTo([.. profile, "Id"], "what is not written is not sent either");
    }

    /// <summary>The five acts that save from an earlier read, and no other: a new one is a reviewed row here.</summary>
    [Fact]
    public void EverySaveOfAProfile_IsOnTheList()
    {
        ApiSourceScan.ProductionSources()
            .Where(source => Regex.IsMatch(source.Source, @"\b_?[uU]serRepository\s*\.UpdateAsync\("))
            .Select(source => Path.GetFileName(source.File))
            .Should().BeEquivalentTo(
            [
                "UpdateProfileCommandHandler.cs", "UpdateUserCommandHandler.cs", "SetProfileImageCommandHandler.cs",
                "RemoveProfileImageCommandHandler.cs", "ExternalLoginCommandHandler.cs",
            ]);
    }
}
