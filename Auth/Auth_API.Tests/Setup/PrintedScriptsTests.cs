using Auth.Domain.ValueObjects;
using Auth_API.Tests.Infrastructure;
using Auth_Setup;

namespace Auth_API.Tests.Setup;

/// <summary>
/// OI-114, T18: a script Auth_Setup prints is run by hand, with whatever client is there. The database refuses to write a
/// table that has a filtered index (error 1934) while QUOTED_IDENTIFIER is off, and sqlcmd leaves it off unless it is
/// asked, so every script turns it on itself.
/// </summary>
/// <remarks>
/// Deliberate break, verified red: the option taken out of one script. The scripts themselves run in sqlcmd, without its
/// switch, in the change's own check.
/// </remarks>
public sealed class PrintedScriptsTests
{
    private static readonly Dictionary<string, string> Scripts = new()
    {
        ["SeededAdministratorBootstrap.cs"] = SeededAdministratorBootstrap.Build(Email.Create("someone@example.org").Value, "$argon2id$hash"),
        ["BreakGlassScript.cs"] = BreakGlassScript.Build("someone@example.org").Value,
        ["PasskeyRpIdMoveScript.cs"] = PasskeyRpIdMoveScript.Build("example.com")!,
    };

    public static TheoryData<string> EveryScript => [.. Scripts.Keys];

    [Theory]
    [MemberData(nameof(EveryScript))]
    public void T18_TheFirstWordsAScriptRuns_TurnTheOptionOn(string file) =>
        Scripts[file].Split('\n').First(line => !line.StartsWith("--", StringComparison.Ordinal))
            .Should().StartWith("SET QUOTED_IDENTIFIER ON; SET XACT_ABORT ON; BEGIN TRANSACTION;");

    [Fact]
    public void T18_EveryScriptIsOnTheList() =>
        Directory.EnumerateFiles(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_Setup"), "*.cs")
            .Where(path => File.ReadAllText(path).Contains("BEGIN TRANSACTION", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Should().BeEquivalentTo(Scripts.Keys);
}
