using System.Text;
using System.Text.RegularExpressions;

namespace Auth.Infrastructure.Notifications.Finishing;

/// <summary>One change to a text: what stands from <c>From</c> to <c>To</c> becomes <c>Text</c>.</summary>
/// <remarks>
/// The changes are made in the message as it was written, so everything else in it stays as it was, Outlook's
/// own markup included. They are cuts, not checks: the caller reads the result again with the parser.
/// </remarks>
internal readonly partial record struct Edit(int From, int To, string Text)
{
    private static readonly HashSet<string> WithoutEndTag = new(StringComparer.OrdinalIgnoreCase) { "base", "embed", "frame", "link", "meta" };

    [GeneratedRegex(@"\G<[a-zA-Z][^ \t\n\f/>]*")]
    private static partial Regex TagName();

    [GeneratedRegex(@"\G[ \t\n\f/]*(?<name>[^ \t\n\f/>][^ \t\n\f/>=]*)(?:[ \t\n\f]*=[ \t\n\f]*(?:""[^""]*""|'[^']*'|[^ \t\n\f>""'][^ \t\n\f>]*|(?=>)))?")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"\G[ \t\n\f/]*>")]
    private static partial Regex TagEnd();

    [GeneratedRegex(@"<(?<end>/?)(?<name>[a-zA-Z][^ \t\n\f/>]*)[^>]*>")]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"</(?<name>[a-zA-Z][^ \t\n\f/>]*)(?=[ \t\n\f/>])")]
    private static partial Regex EndTag();

    [GeneratedRegex(@"\G(?:--!?)?>")]
    private static partial Regex CommentEnd();

    public static string Apply(string text, IEnumerable<Edit> edits)
    {
        var result = new StringBuilder(text.Length);
        var from = 0;
        foreach (var edit in edits.Distinct().OrderBy(edit => edit.From).ThenByDescending(edit => edit.To))
        {
            // Inside what already went.
            if (edit.From < from)
            {
                continue;
            }

            result.Append(text, from, edit.From - from).Append(edit.Text);
            from = edit.To;
        }

        return result.Append(text, from, text.Length - from).ToString();
    }

    /// <summary>Takes an attribute out of the start tag at <paramref name="open"/>, every time it is written there, or puts another value in it.</summary>
    public static IEnumerable<Edit> OfAttribute(string html, int open, string name, string? value = null)
    {
        var written = ReadTag(html, open).Attributes.Where(attribute => string.Equals(attribute.Name, name, StringComparison.OrdinalIgnoreCase));
        return written.Select((attribute, i) => new Edit(
            attribute.From, attribute.To, i == 0 && !string.IsNullOrWhiteSpace(value) ? $" {name}=\"{value}\"" : string.Empty));
    }

    /// <summary>Takes out every element of that name, for one that the parser gives no position for.</summary>
    public static IEnumerable<Edit> OfElements(string html, string name) => AnyTag().Matches(html)
        .Where(tag => tag.Groups["end"].Length == 0 && IsNamed(tag, name))
        .SelectMany(tag => OfElement(html, tag.Index, name));

    /// <summary>Takes out the element that starts at <paramref name="open"/> with what is in it.</summary>
    public static IEnumerable<Edit> OfElement(string html, int open, string name)
    {
        var end = ReadTag(html, open).End;
        if (end < 0)
        {
            return [];
        }

        if (!WithoutEndTag.Contains(name))
        {
            var depth = 1;
            for (var tag = AnyTag().Match(html, end); tag.Success && depth > 0; tag = tag.NextMatch())
            {
                if (IsNamed(tag, name) && (depth += tag.Groups["end"].Length == 0 ? 1 : -1) == 0)
                {
                    end = tag.Index + tag.Length;
                }
            }
        }

        return [new Edit(open, end, string.Empty)];
    }

    /// <summary>Rewrites the content of the style element that starts at <paramref name="open"/>.</summary>
    public static IEnumerable<Edit> OfStyle(string html, int open, Func<string, string> clean) =>
        ContentOf(html, open, "style") is { } content ? [new Edit(content.From, content.To, clean(html[content.From..content.To]))] : [];

    /// <summary>Takes out the comment whose text starts at <paramref name="from"/>, with the marks around it.</summary>
    public static IEnumerable<Edit> OfComment(string html, int from, int length)
    {
        if (from < 0)
        {
            return [];
        }

        var before = html[Math.Max(0, from - 4)..from];
        var mark = before.EndsWith("<!--", StringComparison.Ordinal) ? 4 : before.EndsWith("<!", StringComparison.Ordinal) || before.EndsWith("</", StringComparison.Ordinal) ? 2 : 1;
        return CommentEnd().Match(html, from + length) is { Success: true } end ? [new Edit(from - mark, end.Index + end.Length, string.Empty)] : [];
    }

    /// <summary>Where the text of an element that holds text only starts and ends, null when it is not closed.</summary>
    public static (int From, int To)? ContentOf(string html, int open, string name)
    {
        var from = ReadTag(html, open).End;
        for (var tag = from < 0 ? Match.Empty : EndTag().Match(html, from); tag.Success; tag = tag.NextMatch())
        {
            if (IsNamed(tag, name))
            {
                return (from, tag.Index);
            }
        }

        return null;
    }

    private static bool IsNamed(Match tag, string name) => tag.Groups["name"].ValueSpan.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static (List<(string Name, int From, int To)> Attributes, int End) ReadTag(string html, int open)
    {
        var attributes = new List<(string, int, int)>();
        if (open < 0 || open >= html.Length || TagName().Match(html, open) is not { Success: true } name)
        {
            return (attributes, -1);
        }

        var at = open + name.Length;
        while (Attribute().Match(html, at) is { Success: true } attribute)
        {
            attributes.Add((attribute.Groups["name"].Value, attribute.Index, attribute.Index + attribute.Length));
            at += attribute.Length;
        }

        return (attributes, TagEnd().Match(html, at) is { Success: true } end ? end.Index + end.Length : -1);
    }
}
