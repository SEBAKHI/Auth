using System.Text.RegularExpressions;
using Auth.Application.Features.Applications.GrantApplicationAccess;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.Authorization;

/// <summary>
/// OI-109 T4: a user's role is authority, so every place that writes one must run
/// the grant guards or stay inside one application. Creating a user once wrote
/// platform roles with neither (<c>users:create</c> alone made a super-administrator);
/// this guard lists every writer with why it is safe, and a new one fails it until
/// it is listed.
/// </summary>
public class UserRoleWritersGuardTests
{
    private static readonly List<(string Name, string Source)> Sources = ApiSourceScan.ProductionSources()
        // Line endings normalized: a Windows checkout has CRLF, the repository LF.
        .Select(file => (Path.GetFileName(file.File), file.Source.Replace("\r\n", "\n")))
        .ToList();

    private static string Source(string name) => Sources.Single(s => s.Name == name).Source;

    /// <summary>
    /// Building a user-role row, or handing one to a repository method that stores it.
    /// <c>\bUserRole</c> leaves out <c>OrganizationUserRole</c>, a different table.
    /// </summary>
    private static readonly Regex RoleWrite = new(
        @"\bUserRole\.Create\s*\(|\.\s*AssignToUserAsync\s*\(|\.\s*AssignRoleAsync\s*\(|\.\s*GrantOnceAsync\s*\(");

    /// <summary>
    /// A statement that inserts, updates or merges rows of [dbo].[UserRoles], the
    /// aliased <c>UPDATE alias SET … FROM [dbo].[UserRoles] alias</c> form included.
    /// </summary>
    private static readonly Regex RoleRowStatement = new(
        @"\b(INSERT(\s+INTO)?|MERGE(\s+INTO)?|UPDATE(\s+TOP\s*\([^)]*\))?)\s+(\[?dbo\]?\.)?\[?UserRoles\b"
        + @"|\bUPDATE(\s+TOP\s*\([^)]*\))?\s+\w+\s+SET\b[^;]*?\bFROM\s+(\[?dbo\]?\.)?\[?UserRoles\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Each writer with how many writes it holds: a second write inside a listed
    /// file is a new path too, and must be read before its count is raised here.
    /// </summary>
    private static readonly Dictionary<string, (int Writes, string Reason)> RoleWriters = new()
    {
        ["AssignRoleCommandHandler.cs"] = (2,
            "POST users/{id}/roles: PermissionGrantGuard (no amplification), PlatformGrantFactorGuard and PasswordOrAppGuard run before the write (pinned below)"),
        ["GrantApplicationAccessCommandHandler.cs"] = (2,
            "the invitation's role is scoped to its own application, a non-nullable id, so it never writes platform scope (pinned below)"),
        ["DefaultMemberRoleGranter.cs"] = (1,
            "OI-293 P3: the application's own default role, checked usable at use and guarded against the saver at save, always scoped to the application (pinned below)"),
    };

    private static readonly Dictionary<string, (int Statements, string Reason)> RoleRowStatements = new()
    {
        ["RoleRepository.cs"] = (2, "AssignToUserAsync's update-or-insert: what the two writers above call"),
        ["UserRepository.cs"] = (1, "AssignRoleAsync: no production caller; a new caller fails the writer list above"),
        ["ApplicationDefaultRoleGrantRepository.cs"] = (2,
            "GrantOnceAsync's re-activate-or-insert, always at @ApplicationId: what the default role's grant above calls"),
    };

    private static Dictionary<string, int> CountPerFile(Regex pattern) =>
        Sources.GroupBy(s => s.Name)
            .Select(file => (file.Key, Count: file.Sum(s => pattern.Matches(s.Source).Count)))
            .Where(file => file.Count > 0)
            .ToDictionary(file => file.Key, file => file.Count);

    [Fact]
    public void EveryWriterOfAUsersRole_IsListedWithItsReason()
    {
        Sources.Should().NotBeEmpty();

        var writers = CountPerFile(RoleWrite);

        writers.Should().NotBeEmpty("the scan must find the known writers, or it proves nothing");
        writers.Should().BeEquivalentTo(RoleWriters.ToDictionary(writer => writer.Key, writer => writer.Value.Writes),
            "a new writer of a user's role must run the grant guards or stay inside one application, and be listed here");
    }

    [Fact]
    public void EveryStatementOnUserRoleRows_IsInARepositoryListedHere()
    {
        var files = CountPerFile(RoleRowStatement);

        files.Should().NotBeEmpty("the scan must find the two repository definitions, or it proves nothing");
        files.Should().BeEquivalentTo(RoleRowStatements.ToDictionary(file => file.Key, file => file.Value.Statements),
            "SQL that stores a user's role outside these methods bypasses the writer list above");
    }

    [Fact]
    public void AssignRole_RunsEveryGrantGuardBeforeItWrites()
    {
        var handler = Source("AssignRoleCommandHandler.cs");
        var write = handler.IndexOf(".AssignToUserAsync(", StringComparison.Ordinal);
        write.Should().BePositive();

        foreach (var guard in new[] { "PermissionGrantGuard", "PlatformGrantFactorGuard", "PasswordOrAppGuard" })
        {
            // Injected, then called through the injected field before the row is stored.
            var fields = Regex.Matches(handler, $@"\b{guard}\s+(\w+)\s*[,;)]")
                .Select(declaration => declaration.Groups[1].Value)
                .ToList();
            fields.Should().NotBeEmpty($"{guard} is a constructor dependency");

            var firstCall = fields
                .Select(field => Regex.Match(handler, $@"\b{Regex.Escape(field)}\s*\.\s*\w+\s*\("))
                .Where(call => call.Success)
                .Select(call => call.Index)
                .DefaultIfEmpty(int.MaxValue)
                .Min();
            firstCall.Should().BeLessThan(write, $"{guard} decides before the role is written");
        }
    }

    [Fact]
    public void DefaultMemberRole_ChecksTheRoleBeforeItWrites_AndWritesAtItsApplicationOnly()
    {
        var granter = Source("DefaultMemberRoleGranter.cs");
        var check = granter.IndexOf("_roleUsability.GetUsableRoleAsync(application.Id, roleId", StringComparison.Ordinal);
        var write = granter.IndexOf(".GrantOnceAsync(", StringComparison.Ordinal);

        check.Should().BePositive("the role is re-checked at use: this application's, active, carrying a permission");
        write.Should().BeGreaterThan(check, "the check decides before the role is written");
        Regex.IsMatch(granter[write..], @"^\.GrantOnceAsync\(\s*application\.Id,\s*userId,\s*roleId,\s*WellKnownUserIds\.System,")
            .Should().BeTrue("the role is written at the application the person enters, by the system account");

        var repository = Source("ApplicationDefaultRoleGrantRepository.cs");
        Regex.Matches(repository, @"\bINSERT\s+INTO\s+\[dbo\]\.\[UserRoles\][^;]*VALUES\s*\(\s*@UserId,\s*@RoleId,\s*@ApplicationId,").Count
            .Should().Be(1, "the inserted row is scoped to the application, never NULL (platform)");
    }

    [Fact]
    public void GrantApplicationAccess_WritesTheRoleAtItsApplicationOnly()
    {
        typeof(GrantApplicationAccessCommand).GetProperty(nameof(GrantApplicationAccessCommand.ApplicationId))!
            .PropertyType.Should().Be(typeof(Guid), "a nullable id could be null, which is platform scope");

        var handler = Source("GrantApplicationAccessCommandHandler.cs");
        var creates = Regex.Matches(handler, @"\bUserRole\.Create\s*\((?<arguments>[^;]*)\);");
        creates.Should().NotBeEmpty();
        foreach (var arguments in creates.Select(create => create.Groups["arguments"].Value))
        {
            arguments.Should().Contain("applicationId: request.ApplicationId",
                "the invitation's role belongs to the application it invites to");
        }
    }
}
