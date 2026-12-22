using System.Net;
using System.Text.RegularExpressions;

namespace Auth.Infrastructure.Notifications;

/// <summary>
/// Derives a readable plain-text alternative from a rendered HTML email body.
/// Used when a translation has no explicit BodyText template.
/// </summary>
/// <remarks>
/// It reads what the bounded render made, and runs after it. NonBacktracking keeps the time to find a tag, or to
/// find that there is none, to the length of the message, whatever is in it.
/// </remarks>
public static partial class HtmlToTextConverter
{
    // That mode has no back reference, so each of the two names is written out.
    private static readonly Regex ScriptStyle = Pattern(@"<\s*script[^>]*>.*?<\s*/\s*script\s*>|<\s*style[^>]*>.*?<\s*/\s*style\s*>");
    private static readonly Regex Anchor = Pattern(@"<\s*a\s[^>]*href\s*=\s*[""']([^""']*)[""'][^>]*>(.*?)<\s*/\s*a\s*>");
    private static readonly Regex LineBreak = Pattern(@"<\s*br\s*/?\s*>");
    private static readonly Regex BlockClose = Pattern(@"<\s*/\s*(p|div|h1|h2|h3|h4|h5|h6|li|tr)\s*>");
    private static readonly Regex AnyTag = Pattern("<[^>]+>");

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex HorizontalWhitespaceRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ExcessNewlinesRegex();

    /// <summary>
    /// Converts rendered HTML to plain text: links become "text (url)", block
    /// boundaries become newlines, tags are stripped, and entities are decoded.
    /// </summary>
    public static string Convert(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        var text = ScriptStyle.Replace(html, string.Empty);

        text = Anchor.Replace(text, match =>
        {
            var href = match.Groups[1].Value.Trim();
            var inner = AnyTag.Replace(match.Groups[2].Value, string.Empty).Trim();

            if (string.IsNullOrEmpty(inner) ||
                string.Equals(inner, href, StringComparison.OrdinalIgnoreCase))
            {
                return href;
            }

            return $"{inner} ({href})";
        });

        text = LineBreak.Replace(text, "\n");
        text = BlockClose.Replace(text, "\n\n");
        text = AnyTag.Replace(text, string.Empty);
        text = WebUtility.HtmlDecode(text);

        var lines = text.Split('\n').Select(line => HorizontalWhitespaceRegex().Replace(line, " ").Trim());
        text = string.Join('\n', lines);
        text = ExcessNewlinesRegex().Replace(text, "\n\n");

        return text.Trim();
    }

    private static Regex Pattern(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
}
