using System.Text.RegularExpressions;
using Auth.Application.Features.Notifications.Common;
using Auth.Domain.Constants;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// The notification content the product ships, read from the seed scripts themselves: every template
/// in every language, the layout around them, and each type's sample data.
/// </summary>
internal static class SeededNotifications
{
    private const string TypesSeed = "10_NotificationTypes.sql";
    private const string LayoutsSeed = "11_NotificationLayouts.sql";
    private const string TemplatesSeed = "12_NotificationTemplates.sql";

    /// <summary>
    /// Every version of the 29 seeded templates (the last added is account-created-by-admin): seven were
    /// rewritten since their first version, and a database may still publish the earlier one.
    /// </summary>
    public const int TemplateVersionCount = 36;

    public static List<(string Ordinal, int Version, string Language, string Subject, string Body)> Translations()
    {
        var translations = Regex.Matches(Seed(TemplatesSeed),
                @"'44000000-0000-(?<version>\d{4})-(?<ordinal>\d{4})-0000000000\d\d', '43000000-0000-0000-\d{4}-0000000000\d\d', N'(?<lang>[a-z]{2})', N'(?<subject>(?:[^']|'')*)',\s*N'(?<body>(?:[^']|'')*)'",
                RegexOptions.Singleline)
            .Select(row => (
                row.Groups["ordinal"].Value,
                Math.Max(1, int.Parse(row.Groups["version"].Value)),
                row.Groups["lang"].Value,
                Unescape(row.Groups["subject"].Value),
                Unescape(row.Groups["body"].Value)))
            .ToList();
        translations.Should().HaveCount(TemplateVersionCount * Languages.Supported.Count, "every version is seeded in seven languages");
        return translations;
    }

    public static (string Content, string Strings) Layout()
    {
        var seed = Seed(LayoutsSeed);
        string Declared(string name) => Unescape(Regex.Match(
            seed, $@"DECLARE @{name} NVARCHAR\(MAX\) = N'(?<value>(?:[^']|'')*)';", RegexOptions.Singleline)
            .Groups["value"].Value);

        var content = Declared("LayoutContent");
        content.Should().Contain("{{ content | raw }}", "the seeded layout wraps the body");
        return (content, Declared("LayoutStrings"));
    }

    public static string SampleDataOf(string ordinal)
    {
        var seed = Seed(TypesSeed);
        var typeId = $"40000000-0000-0000-0000-0000000000{ordinal[2..]}";
        var start = seed.IndexOf($"IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '{typeId}')", StringComparison.Ordinal);
        start.Should().BePositive($"{typeId} is the type of template {ordinal}");
        var block = seed[start..seed.IndexOf("\nEND", start, StringComparison.Ordinal)];
        var sample = Regex.Match(block, @"N'(?<json>\{(?:[^']|'')*\})',\s*1,\s*GETUTCDATE\(\)", RegexOptions.Singleline);
        sample.Success.Should().BeTrue($"{typeId} is seeded with sample data");
        return Unescape(sample.Groups["json"].Value);
    }

    /// <summary>
    /// The values a template is rendered with to walk both sides of its conditions: its sample data, then
    /// the same data with one variable changed at a time to every value the source compares it with, to its
    /// opposite, to nothing, and, where the template loops, to a list.
    /// </summary>
    public static IEnumerable<(string Name, Dictionary<string, object?> Variables)> States(string ordinal, string source)
    {
        var sample = NotificationMapping.ParseSampleData(SampleDataOf(ordinal));
        yield return ("sample", sample);

        foreach (var (variable, value) in sample)
        {
            foreach (var other in OtherValues(variable, value, source).Distinct())
            {
                yield return ($"{variable}={other ?? "nothing"}", new Dictionary<string, object?>(sample, StringComparer.Ordinal) { [variable] = other });
            }
        }
    }

    private static IEnumerable<object?> OtherValues(string variable, object? value, string source)
    {
        var name = Regex.Escape(variable);
        if (!Regex.IsMatch(source, $@"\{{%[^%]*\b{name}\b"))
        {
            yield break;
        }

        if (Regex.IsMatch(source, $@"\{{% for \w+ in {name} "))
        {
            yield return new List<object?>
            {
                new Dictionary<string, object?> { ["Name"] = "Work laptop", ["CreatedAt"] = "2026-01-05 10:30 UTC", ["LastUsedAt"] = "2026-02-01 08:00 UTC" },
                new Dictionary<string, object?> { ["Name"] = "Phone", ["CreatedAt"] = "2026-01-06 11:30 UTC", ["LastUsedAt"] = null },
            };
        }

        foreach (System.Text.RegularExpressions.Match compared in Regex.Matches(source, $@"\b{name} == ""(?<value>[^""]*)"""))
        {
            yield return compared.Groups["value"].Value;
        }

        foreach (System.Text.RegularExpressions.Match cases in Regex.Matches(source, $@"\{{% case {name} %\}}(?<whens>.*?)\{{% endcase %\}}", RegexOptions.Singleline))
        {
            foreach (System.Text.RegularExpressions.Match when in Regex.Matches(cases.Groups["whens"].Value, @"\{% when ""(?<value>[^""]*)"" %\}"))
            {
                yield return when.Groups["value"].Value;
            }
        }

        yield return value switch
        {
            bool set => !set,
            long and not 0 => 0L,
            long => 3L,
            null => "Example value",
            _ => null,
        };
        yield return value is string ? "" : null;
    }

    private static string Unescape(string literal) => literal.Replace("''", "'");

    private static string Seed(string fileName) =>
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Scripts", "SeedData", fileName));
}
