using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Application.Features.Notifications.Common;
using Auth.Domain.Constants;
using Auth.Infrastructure.Notifications;
using Auth_API.Modules.UserManagement.EventHandlers;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// Pins the seed behind the welcome message (account-created-by-admin) to the handler that sends it: its
/// catalogue is the handler's variables, and in each of the seven languages it resolves completely, isolates
/// the name, and links to the sign-in page and the security page and nowhere else. It holds no secret: no code,
/// no token, nothing that signs anybody in.
/// </summary>
/// <remarks>Deliberate breaks, verified red: the button pointed at the security page; one language's link to the security page dropped.</remarks>
public class AccountCreatedByAdminSeedContractTests
{
    private const string Ordinal = "0030";
    private const string SignIn = "https://example.com/login";
    private const string Security = "https://example.com/profile?tab=security";

    private readonly FluidTemplateRenderer _renderer = new(TimeProvider.System);

    private static string Seed(string file) =>
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Scripts", "SeedData", file)).Replace("\r\n", "\n");

    private static string TypeBlock()
    {
        var seed = Seed("10_NotificationTypes.sql");
        return seed[seed.IndexOf("WHERE [Id] = '40000000-0000-0000-0000-000000000030'", StringComparison.Ordinal)..];
    }

    private static IReadOnlyList<(string Language, string Subject, string Body)> Translations() =>
        Regex.Matches(Seed("12_NotificationTemplates.sql"), $@"\('44000000-0000-0000-{Ordinal}-\d+', '43000000-0000-0000-0000-00000000{Ordinal}', N'(\w\w)', N'((?:[^']|'')*)',\s*N'((?:[^']|'')*)'\)")
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value.Replace("''", "'"), m.Groups[3].Value.Replace("''", "'")))
            .ToList();

    private static Dictionary<string, object?> Model() => new()
    {
        ["UserName"] = "Rana <b>",
        ["SignInLink"] = SignIn,
        ["ManageSecurityLink"] = Security,
        ["Platform"] = new Dictionary<string, object?> { ["Name"] = "Example Platform" },
    };

    [Fact]
    public void TheType_IsASystemType_WhoseCatalogueAndSample_AreTheHandlersVariables()
    {
        var block = TypeBlock();
        block.Should().Contain($"N'{NotificationTypeCodes.AccountCreatedByAdmin}'");
        NotificationTypeCodes.SystemCodes.Should().Contain(NotificationTypeCodes.AccountCreatedByAdmin,
            "the only way a person added without a password learns the account exists");
        NotificationTypeCodes.SensitiveContentCodes.Should().NotContain(NotificationTypeCodes.AccountCreatedByAdmin, "it carries no secret");

        var catalogue = Regex.Match(block, @"N'(\[\{""name"".*?\])',", RegexOptions.Singleline).Groups[1].Value.Replace("''", "'");
        JsonDocument.Parse(catalogue).RootElement.EnumerateArray().Select(variable => variable.GetProperty("name").GetString())
            .Should().Equal(WelcomeMessageNotificationEventHandler.Variables);
        var sample = NotificationMapping.ParseSampleData(
            Regex.Match(block, @"N'(\{""UserName"".*?\})',", RegexOptions.Singleline).Groups[1].Value.Replace("''", "'"));
        sample.Keys.Should().BeEquivalentTo(WelcomeMessageNotificationEventHandler.Variables);
    }

    [Fact]
    public void TheTemplate_IsPublished_InSevenLanguages()
    {
        Seed("12_NotificationTemplates.sql").Should().Contain("SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000030'");
        Translations().Select(t => t.Language).Should().BeEquivalentTo(Languages.Supported);
        Translations().Select(t => t.Subject).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void EveryLanguage_LeadsToTheSignInPage_MentionsTheSecurityPage_AndHoldsNoSecret()
    {
        foreach (var (language, subject, body) in Translations())
        {
            subject.Should().NotContain("{", language);
            var rendered = _renderer.Render(body, Model(), language, encodeHtml: true);
            rendered.IsError.Should().BeFalse(language);
            var html = rendered.Value;

            html.Should().NotContain("{{").And.NotContain("{%").And.Contain("Example Platform");
            html.Should().Contain("<span dir=\"auto\">Rana &lt;b&gt;</span>", $"{language} isolates the name, and encodes it");
            Regex.Match(html, "<a class=\"button\" href=\"([^\"]*)\"").Groups[1].Value.Should().Be(SignIn, $"{language}: the one button signs in");
            Regex.Matches(html, "href=\"([^\"]*)\"").Select(m => m.Groups[1].Value).Distinct()
                .Should().BeEquivalentTo([SignIn, Security], $"{language} links to the two pages and nowhere else");
            body.Should().NotContainAny(["Code", "Token", "Otp"], $"{language} carries no secret");
        }
    }
}
