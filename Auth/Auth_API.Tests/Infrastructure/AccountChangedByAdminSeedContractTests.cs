using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Application.Features.Notifications.Common;
using Auth.Domain.Constants;
using Auth.Infrastructure.Notifications;
using Auth_API.Modules.UserManagement.EventHandlers;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// Pins the seed data behind the account-changed-by-admin email to the constants and the handler that
/// send it: its catalogue is exactly the handler's variables, and in each of the seven languages every
/// kind of change has a heading and a sentence of its own, resolves completely, names only what it
/// has, isolates every value, and links to nothing but the person's own page, when they have one. A
/// seeded version never passes the console's publish gate, so a broken template would show here
/// before it reaches an inbox.
/// </summary>
/// <remarks>Deliberate breaks, verified red: one kind's sentence dropped in one language; the button shown without a link; a catalogue name changed.</remarks>
public class AccountChangedByAdminSeedContractTests
{
    private const string Ordinal = "0029";
    private const string OwnPage = "https://example.com/profile";
    private static readonly string[] Shut = [AccountChangeKinds.Locked, AccountChangeKinds.Deactivated, AccountChangeKinds.Deleted];

    private readonly FluidTemplateRenderer _renderer = new(TimeProvider.System);

    private static string Seed(string file) =>
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Scripts", "SeedData", file)).Replace("\r\n", "\n");

    private static string TypeBlock()
    {
        var seed = Seed("10_NotificationTypes.sql");
        return seed[seed.IndexOf("WHERE [Id] = '40000000-0000-0000-0000-000000000029'", StringComparison.Ordinal)..];
    }

    private static Dictionary<string, object?> Sample() =>
        NotificationMapping.ParseSampleData(Regex.Match(TypeBlock(), @"N'(\{""UserName"".*?\})',", RegexOptions.Singleline).Groups[1].Value.Replace("''", "'"));

    private static IReadOnlyList<(string Language, string Subject, string Body)> Translations() =>
        Regex.Matches(Seed("12_NotificationTemplates.sql"), $@"\('44000000-0000-0000-{Ordinal}-\d+', '43000000-0000-0000-0000-00000000{Ordinal}', N'(\w\w)', N'((?:[^']|'')*)',\s*N'((?:[^']|'')*)'\)")
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value.Replace("''", "'"), m.Groups[3].Value.Replace("''", "'")))
            .ToList();

    private string Render(string template, Dictionary<string, object?> model, string language)
    {
        var rendered = _renderer.Render(template, model, language, encodeHtml: true);
        rendered.IsError.Should().BeFalse($"{language}: {(rendered.IsError ? rendered.FirstError.Description : "")}");
        return rendered.Value;
    }

    /// <summary>What the handler hands the template for one kind of change.</summary>
    private static Dictionary<string, object?> Model(string kind)
    {
        var model = AccountChangedByAdministratorNotificationEventHandler.Variables.ToDictionary(name => name, name => (object?)(name.EndsWith("Changed", StringComparison.Ordinal) ? false : null));
        model["Platform"] = new Dictionary<string, object?> { ["Name"] = "Example Platform" };
        (model["UserName"], model["ChangeKind"], model["OccurredAtUtc"]) = ("Rana <b>", kind, "2026-12-21 18:05:00Z");
        model["AccountLink"] = Shut.Contains(kind) ? null : OwnPage;
        model["LockedUntilUtc"] = kind == AccountChangeKinds.Locked ? "2026-12-22 18:05:00Z" : null;
        model["RoleName"] = kind.StartsWith("role", StringComparison.Ordinal) ? "Auditor" : null;
        model["PermissionName"] = kind.StartsWith("permission", StringComparison.Ordinal) ? "View Users" : null;
        model["ApplicationName"] = kind.EndsWith("removed", StringComparison.Ordinal) ? "Shop" : null;
        return model;
    }

    [Fact]
    public void TheType_IsASystemType_WhoseCatalogueAndSample_AreTheHandlersVariables()
    {
        var block = TypeBlock();
        block.Should().Contain($"N'{NotificationTypeCodes.AccountChangedByAdmin}'");
        NotificationTypeCodes.SystemCodes.Should().Contain(NotificationTypeCodes.AccountChangedByAdmin,
            "whoever administers the platform must not be able to switch off what tells people about administrators");
        NotificationTypeCodes.SensitiveContentCodes.Should().NotContain(NotificationTypeCodes.AccountChangedByAdmin, "it carries no secret");

        var catalogue = Regex.Match(block, @"N'(\[\{""name"".*?\])',", RegexOptions.Singleline).Groups[1].Value.Replace("''", "'");
        JsonDocument.Parse(catalogue).RootElement.EnumerateArray().Select(variable => variable.GetProperty("name").GetString())
            .Should().Equal(AccountChangedByAdministratorNotificationEventHandler.Variables);
        Sample().Keys.Where(key => key != "Platform").Should().BeEquivalentTo(AccountChangedByAdministratorNotificationEventHandler.Variables);
        AccountChangeKinds.All.Should().Contain((string)Sample()["ChangeKind"]!);
    }

    [Fact]
    public void TheTemplate_IsPublished_InSevenLanguages()
    {
        Seed("12_NotificationTemplates.sql").Should().Contain("SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000029'");
        Translations().Select(t => t.Language).Should().BeEquivalentTo(Languages.Supported);
        Translations().Select(t => t.Subject).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void EveryKind_HasItsOwnWords_InEveryLanguage()
    {
        foreach (var (language, subject, body) in Translations())
        {
            subject.Should().NotContain("{", "a list of messages names nobody's change");
            var headings = new List<string>();
            var sentences = new List<string>();
            foreach (var kind in AccountChangeKinds.All)
            {
                var html = Render(body, Model(kind), language);

                html.Should().NotContain("{{").And.NotContain("{%").And.Contain("Example Platform").And.Contain("Rana &lt;b&gt;");
                headings.Add(Regex.Match(html, "<h1>(.*?)</h1>").Groups[1].Value);
                sentences.Add(Regex.Matches(html, "<p class=\"message\">(.*?)</p>")[1].Groups[1].Value);
                Regex.Matches(html, "href=\"([^\"]*)\"").Select(m => m.Groups[1].Value).Distinct()
                    .Should().BeEquivalentTo(Shut.Contains(kind) ? [] : new[] { OwnPage }, $"{language} {kind}");
                foreach (var (name, value) in Model(kind).Where(pair => pair.Key is "RoleName" or "PermissionName" or "ApplicationName" or "LockedUntilUtc" or "OccurredAtUtc"))
                {
                    if (value is string shown)
                    {
                        html.Should().Contain($"<span dir=\"auto\">{shown}</span>", $"{language} {kind} shows {name} in its own run");
                    }
                }

                html.Should().NotContain("<span dir=\"auto\"></span>", $"{language} {kind} leaves out what it does not have");
            }

            headings.Should().OnlyHaveUniqueItems(language).And.NotContain(string.Empty);
            sentences.Should().OnlyHaveUniqueItems(language).And.NotContain(string.Empty);
        }
    }

    /// <summary>The console locks without an end, so the email must not promise one.</summary>
    [Fact]
    public void ALock_SaysWhenItEnds_OrThatAnAdministratorEndsIt()
    {
        foreach (var (language, _, body) in Translations())
        {
            var open = Model(AccountChangeKinds.Locked);
            open["LockedUntilUtc"] = null;
            var sentences = new[] { Model(AccountChangeKinds.Locked), open }
                .Select(model => Regex.Matches(Render(body, model, language), "<p class=\"message\">(.*?)</p>")[1].Groups[1].Value);

            sentences.Should().OnlyHaveUniqueItems(language);
        }
    }

    [Fact]
    public void AChangeOfDetails_NamesEachOfThem()
    {
        string[] flags = ["NameChanged", "PhoneChanged", "LanguageChanged", "TimeZoneChanged", "PictureChanged"];
        foreach (var (language, _, body) in Translations())
        {
            var none = Render(body, Model(AccountChangeKinds.Updated), language);
            var each = flags.Select(flag =>
            {
                var model = Model(AccountChangeKinds.Updated);
                model[flag] = true;
                return Render(body, model, language);
            }).ToList();

            each.Should().OnlyHaveUniqueItems(language).And.OnlyContain(html => html.Length > none.Length);
        }
    }
}
