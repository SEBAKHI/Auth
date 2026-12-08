using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Application.Features.Notifications.Common;
using Auth.Domain.Constants;
using Auth.Infrastructure.Notifications;
using Auth_API.Modules.Authentication.EventHandlers;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// S25 PR C (TS11, C8, AD8, AD11): pins the seed data behind the unusual-sign-in email to the
/// constant and the handler that send it. The type takes the next free id as a system type,
/// outside <c>SensitiveContentCodes</c> (an administrator must be able to read what an owner
/// was told); its catalogue is exactly the handler's variables; its template ships in all
/// seven languages, published, renders with every reason and with unknown names, carries
/// DB-IP's attribution (both links) in every language, isolates every value in its own run,
/// links to nothing but the reset page and the two attribution pages, and names no value
/// from the IP data in its subject. A seeded version never passes the console's publish
/// gate, so this is where a broken template would show before it reaches an inbox.
/// </summary>
/// <remarks>Deliberate break: drop the DB-IP link from the <c>ur</c> translation; red.</remarks>
public class UnusualSignInSeedContractTests
{
    private const string TypesSeed = "10_NotificationTypes.sql";
    private const string TemplatesSeed = "12_NotificationTemplates.sql";
    private const string TypeId = "40000000-0000-0000-0000-000000000028";
    private const string TemplateId = "42000000-0000-0000-0000-000000000028";
    private const string VersionId = "43000000-0000-0000-0000-000000000028";
    private const string DbIpLink = "<a href=\"https://db-ip.com\">IP Geolocation by DB-IP</a>";
    private const string LicenceLink = "<a href=\"https://creativecommons.org/licenses/by/4.0/\">CC BY 4.0</a>";
    private const string ResetLink = "https://example.com/forgot-password";

    private static readonly string[] Reasons = ["NewCountry", "NewDeviceOnNewNetwork", "AfterFailures", "Dormant"];
    /// <summary>
    /// Every value the email shows, the greeting's name included (REVIEW 211 F7: the name falls
    /// back to the email address). Deliberate break: remove the span from <c>fa</c>'s greeting.
    /// </summary>
    private static readonly string[] IsolatedValues = ["UserName", "CountryName", "NetworkName", "IpAddress", "DeviceName", "SignedInAt"];

    private readonly FluidTemplateRenderer _renderer = new(TimeProvider.System);

    [Fact]
    public void TheType_IsTheNextFreeId_ASystemType_NotSensitive_InsideTheSeedsSingleBatch()
    {
        var seed = File.ReadAllText(SeedPath(TypesSeed));
        var ids = Regex.Matches(seed, @"IF NOT EXISTS \(SELECT 1 FROM \[dbo\]\.\[NotificationTypes\] WHERE \[Id\] = '40000000-0000-0000-0000-0000000000(\d\d)'")
            .Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();

        ids.Max().Should().Be(28, "the next free id after OI-215's 0027");
        ids.Should().OnlyHaveUniqueItems();

        var block = TypeBlock(seed);
        block.Should().Contain($"N'{NotificationTypeCodes.UnusualSignIn}'");
        block.Should().MatchRegex(@"N'[^']*(?:''[^']*)*',\s*1,\s*N'\[", "IsSystem = 1: the flag the unpublish and delete guards read");
        NotificationTypeCodes.SystemCodes.Should().Contain(NotificationTypeCodes.UnusualSignIn,
            "the startup check reports a missing published template only for system codes");
        NotificationTypeCodes.SensitiveContentCodes.Should().NotContain(NotificationTypeCodes.UnusualSignIn,
            "no secret: an administrator must be able to read what an owner was told (AD11)");
        NotificationTypeCodes.DeliveryRequiredCodes.Should().NotContain(NotificationTypeCodes.UnusualSignIn);

        var lastGo = Regex.Matches(seed, @"^\s*GO\s*$", RegexOptions.Multiline).Last().Index;
        seed.IndexOf(TypeId, StringComparison.Ordinal).Should().BeLessThan(lastGo, "inside the batch that declares @SystemUserId");
    }

    [Fact]
    public void TheCatalogue_AndTheSample_AreExactlyTheHandlersVariables()
    {
        var block = TypeBlock(File.ReadAllText(SeedPath(TypesSeed)));
        var variablesJson = Regex.Match(block, @"N'(\[\{""name"".*?\])',", RegexOptions.Singleline).Groups[1].Value.Replace("''", "'");
        var names = JsonDocument.Parse(variablesJson).RootElement.EnumerateArray()
            .Select(variable => variable.GetProperty("name").GetString())
            .ToList();

        names.Should().Equal(UnusualSignInNotificationEventHandler.Variables,
            "the catalogue is the contract between the handler and its seven templates");
        Sample().Keys.Where(key => key != "Platform").Should().BeEquivalentTo(UnusualSignInNotificationEventHandler.Variables,
            "the sample renders every variable in the console's preview and test send");
        foreach (var reason in Reasons)
        {
            Sample()[reason].Should().BeOfType<bool>($"{reason} is a flag the templates test");
        }
    }

    [Fact]
    public void TheTemplate_IsGlobal_Published_AndShipsSevenTranslations()
    {
        var seed = File.ReadAllText(SeedPath(TemplatesSeed));

        seed.Should().Contain($"VALUES ('{TemplateId}', '{TypeId}', NULL, 1, N'en'", "a global Email template bound to its type");
        seed.Should().Contain($"SET [PublishedVersionId] = '{VersionId}'", "an unpublished template fails at send time");
        Translations().Select(t => t.Language).Should().BeEquivalentTo(Languages.Supported);
    }

    [Fact]
    public void BothSeeds_KeepTheirByteOrderMark()
    {
        foreach (var file in new[] { TypesSeed, TemplatesSeed })
        {
            var bytes = File.ReadAllBytes(SeedPath(file));
            (bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF).Should().BeTrue(
                $"{file} carries Arabic, Chinese, Urdu and Persian, and sqlcmd mangles them without a BOM");
        }
    }

    [Fact]
    public void EveryTranslation_RendersEveryReasonAndUnknownNames_LeavingNothingUnresolved()
    {
        foreach (var (language, subject, body) in Translations())
        {
            Regex.Matches(subject + body, @"\{\{\s*([A-Za-z_][\w.]*)\s*\}\}|\{%\s*if\s+([A-Za-z_]\w*)\s*%\}")
                .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
                .Where(name => !name.StartsWith("Platform.", StringComparison.Ordinal))
                .Should().BeSubsetOf(UnusualSignInNotificationEventHandler.Variables,
                    $"the {language} translation names only what the handler passes");

            var reasonTexts = new List<string>();
            foreach (var reason in Reasons)
            {
                var model = Model(Reasons.ToDictionary(r => r, r => (object?)(r == reason)));
                var rendered = Render(body, model, language, encodeHtml: true);
                reasonTexts.Add(rendered);
                rendered.Should().Contain("Example Platform");
            }

            reasonTexts.Distinct().Should().HaveCount(Reasons.Length, $"the {language} template words each reason apart");

            var none = Render(body, Model(Reasons.ToDictionary(r => r, _ => (object?)false)), language, encodeHtml: true);
            reasonTexts.Should().OnlyContain(text => text.Length > none.Length, $"each {language} reason adds its own line");

            var unknown = Model(new Dictionary<string, object?> { ["CountryName"] = null, ["NetworkName"] = null });
            var withoutPlace = Render(body, unknown, language, encodeHtml: true);
            withoutPlace.Should().NotContain("Germany").And.NotContain("Example Telecom")
                .And.NotContain("<span dir=\"auto\"></span>", $"the {language} template leaves out the line of a name it does not have");

            Render(subject, Model(), language, encodeHtml: false).Should().NotContain("{{");
        }
    }

    [Fact]
    public void EveryTranslation_CarriesTheAttribution_AndLinksToNothingElse()
    {
        foreach (var (language, _, body) in Translations())
        {
            var rendered = Render(body, Model(), language, encodeHtml: true);

            rendered.Should().Contain(DbIpLink, $"DB-IP's licence asks for its attribution in the {language} email")
                .And.Contain(LicenceLink, $"and for the licence's link in the {language} email");
            Regex.Matches(rendered, @"href=""([^""]*)""").Select(m => m.Groups[1].Value).Distinct()
                .Should().BeEquivalentTo(
                    [ResetLink, "https://db-ip.com", "https://creativecommons.org/licenses/by/4.0/"],
                    $"the {language} email has no action link: only the reset page and the attribution (AD8)");
        }
    }

    [Fact]
    public void EveryTranslation_IsolatesEachValue_AndNeverForcesADirection()
    {
        foreach (var (language, subject, body) in Translations())
        {
            foreach (var value in IsolatedValues)
            {
                body.Should().Contain($"<span dir=\"auto\">{{{{ {value} }}}}</span>",
                    $"{value} is its own bidirectional run in the {language} email, never reordered with the text around it");
            }

            body.Should().NotContain("dir=\"ltr\"").And.NotContain("dir=\"rtl\"", "a value is never forced to one direction");
            foreach (var value in IsolatedValues)
            {
                subject.Should().NotContain(value, $"the {language} subject names no value from the request: it is not encoded, and it would read like phishing");
            }
        }
    }

    private string Render(string source, IReadOnlyDictionary<string, object?> model, string language, bool encodeHtml)
    {
        var rendered = _renderer.RenderTracking(source, model, language, encodeHtml, out var missing);
        rendered.IsError.Should().BeFalse($"the {language} template must parse");
        missing.Should().BeEmpty($"the {language} template names only catalogued variables");
        rendered.Value.Should().NotContain("{{").And.NotContain("{%");
        return rendered.Value;
    }

    private static Dictionary<string, object?> Sample()
    {
        var block = TypeBlock(File.ReadAllText(SeedPath(TypesSeed)));
        var sampleJson = Regex.Match(block, @"N'(\{""[^']*\})',\s*1,\s*GETUTCDATE\(\)", RegexOptions.Singleline).Groups[1].Value.Replace("''", "'");
        var model = NotificationMapping.ParseSampleData(sampleJson);
        model["Platform"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["Name"] = "Example Platform" };
        return model;
    }

    /// <summary>The sample, the way the console's preview and test send read it, with some values replaced.</summary>
    private static IReadOnlyDictionary<string, object?> Model(IReadOnlyDictionary<string, object?>? overrides = null)
    {
        var model = Sample();
        foreach (var (key, value) in overrides ?? new Dictionary<string, object?>())
        {
            model[key] = value;
        }

        return model;
    }

    private static List<(string Language, string Subject, string Body)> Translations()
    {
        var seed = File.ReadAllText(SeedPath(TemplatesSeed));
        var rows = Regex.Matches(seed,
            $@"'44000000-0000-0000-0028-0000000000\d\d', '{VersionId}', N'(?<lang>[a-z]{{2}})', N'(?<subject>(?:[^']|'')*)',\s*N'(?<body>(?:[^']|'')*)'",
            RegexOptions.Singleline);
        rows.Should().HaveCount(Languages.Supported.Count, "one translation per supported language");

        return rows.Select(row => (
            row.Groups["lang"].Value,
            row.Groups["subject"].Value.Replace("''", "'"),
            row.Groups["body"].Value.Replace("''", "'"))).ToList();
    }

    private static string TypeBlock(string seed)
    {
        var start = seed.IndexOf($"IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '{TypeId}')", StringComparison.Ordinal);
        start.Should().BePositive($"{TypeId} needs a guarded insert");
        var end = seed.IndexOf("\nEND", start, StringComparison.Ordinal);
        return seed[start..end];
    }

    private static string SeedPath(string fileName) =>
        Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Scripts", "SeedData", fileName);
}
