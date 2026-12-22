using System.Text.RegularExpressions;

namespace Auth.Infrastructure.Notifications.Finishing;

/// <summary>
/// The tags of a message as they are written in it, to take one out or to change what it says. Each part of the
/// message is looked at once however many cuts are asked for: a message can hold tens of thousands of tags.
/// </summary>
internal sealed partial class WrittenTags(string html)
{
    private static readonly HashSet<string> WithoutEndTag = new(StringComparer.OrdinalIgnoreCase) { "base", "embed", "frame", "link", "meta" };

    /// <summary>Where the element that starts at a place ends, for every one that is closed.</summary>
    private readonly Lazy<Dictionary<int, int>> _ends = new(() => ReadEnds(html));

    /// <summary>The tag that was read last: every attribute of a tag is asked for before the next tag.</summary>
    private (int Open, ILookup<string, (int From, int To)> Attributes, int End)? _tag;

    [GeneratedRegex(@"\G<[a-zA-Z][^ \t\n\f/>]*")]
    private static partial Regex TagName();

    [GeneratedRegex(@"\G[ \t\n\f/]*(?<name>[^ \t\n\f/>][^ \t\n\f/>=]*)(?:[ \t\n\f]*=[ \t\n\f]*(?:""[^""]*""|'[^']*'|[^ \t\n\f>""'][^ \t\n\f>]*|(?=>)))?")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"\G[ \t\n\f/]*>")]
    private static partial Regex TagEnd();

    /// <summary>Any tag up to the first &gt; after its name.</summary>
    [GeneratedRegex(@"<(?<end>/?)(?<name>(?>[a-zA-Z][^ \t\n\f/>]*))[^>]*>")]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"</(?<name>[a-zA-Z][^ \t\n\f/>]*)(?=[ \t\n\f/>])")]
    private static partial Regex EndTag();

    [GeneratedRegex(@"\G(?:--!?)?>")]
    private static partial Regex CommentEnd();

    /// <summary>Takes an attribute out of the start tag at <paramref name="open"/>, every time it is written there, or puts another value in it.</summary>
    public IEnumerable<Edit> OfAttribute(int open, string name, string? value = null) =>
        ReadTag(open).Attributes[name].Select((attribute, i) => new Edit(
            attribute.From, attribute.To, i == 0 && !string.IsNullOrWhiteSpace(value) ? $" {name}=\"{value}\"" : string.Empty));

    /// <summary>Takes out every element of that name, for one that the parser gives no position for.</summary>
    public IEnumerable<Edit> OfElements(string name) =>
        AnyTag().Matches(html).Where(tag => tag.Groups["end"].Length == 0 && IsNamed(tag, name)).SelectMany(tag => OfElement(tag.Index, name));

    /// <summary>Takes out the element that starts at <paramref name="open"/> with what is in it.</summary>
    public IEnumerable<Edit> OfElement(int open, string name)
    {
        var end = ReadTag(open).End;
        if (end < 0)
        {
            return [];
        }

        return [new Edit(open, WithoutEndTag.Contains(name) ? end : Math.Max(end, _ends.Value.GetValueOrDefault(open)), string.Empty)];
    }

    /// <summary>Rewrites the content of the style element that starts at <paramref name="open"/>.</summary>
    public IEnumerable<Edit> OfStyle(int open, Func<string, string> clean) =>
        ContentOf(open, "style") is { } content ? [new Edit(content.From, content.To, clean(html[content.From..content.To]))] : [];

    /// <summary>Takes out the comment whose text starts at <paramref name="from"/>, with the marks around it.</summary>
    public IEnumerable<Edit> OfComment(int from, int length)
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
    public (int From, int To)? ContentOf(int open, string name)
    {
        var from = ReadTag(open).End;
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

    private static Dictionary<int, int> ReadEnds(string html)
    {
        var ends = new Dictionary<int, int>();
        var open = new Dictionary<string, Stack<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (Match tag in AnyTag().Matches(html))
        {
            var name = tag.Groups["name"].Value;
            if (!open.TryGetValue(name, out var starts))
            {
                open[name] = starts = new Stack<int>();
            }

            if (tag.Groups["end"].Length == 0)
            {
                starts.Push(tag.Index);
            }
            else if (starts.TryPop(out var start))
            {
                ends[start] = tag.Index + tag.Length;
            }
        }

        return ends;
    }

    private (int Open, ILookup<string, (int From, int To)> Attributes, int End) ReadTag(int open)
    {
        if (_tag is { } read && read.Open == open)
        {
            return read;
        }

        var attributes = new List<(string Name, int From, int To)>();
        var end = -1;
        if (open >= 0 && open < html.Length && TagName().Match(html, open) is { Success: true } name)
        {
            var at = open + name.Length;
            while (Attribute().Match(html, at) is { Success: true } attribute)
            {
                attributes.Add((attribute.Groups["name"].Value, attribute.Index, attribute.Index + attribute.Length));
                at += attribute.Length;
            }

            end = TagEnd().Match(html, at) is { Success: true } last ? last.Index + last.Length : -1;
        }

        var tag = (open, attributes.ToLookup(attribute => attribute.Name, attribute => (attribute.From, attribute.To), StringComparer.OrdinalIgnoreCase), end);
        _tag = tag;
        return tag;
    }
}
