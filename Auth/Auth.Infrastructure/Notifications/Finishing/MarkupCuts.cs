using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using AngleSharp.Html.Parser.Tokens;
using AngleSharp.Text;

namespace Auth.Infrastructure.Notifications.Finishing;

/// <summary>
/// Whether every program cuts one part of a message into tags and words in the same places, seen from where the
/// parser cuts it.
/// </summary>
/// <remarks>
/// Programs read HTML in ways of their own. One ends every tag at the first &gt;, another drops a tag that it does
/// not know and reads on inside it. They agree when a &lt; that could start something stands only where the parser
/// starts a tag or a comment, and every tag is written in the way that all of them read: then none can find a tag
/// inside another one, or in the words.
/// </remarks>
internal sealed class MarkupCuts(string part)
{
    private const string SpaceOrSlash = @"[ \t\r\n/]";

    /// <summary>U+FEFF and its like are spaces for some programs and nothing for others, so they stand between quotes only.</summary>
    private const string Word = @"[^\s\p{Cc}\p{Cf}""'`<>/=]+";
    private const string Is = @"[ \t\r\n]*=[ \t\r\n]*";
    private const string InQuotes = @"(?:""[^""]*""|'[^']*')";
    private const string WithoutQuotes = @"[^\s\p{Cc}\p{Cf}""'`<>]+";
    private const string CommentStart = "<!--";
    private const string CommentEnd = "-->";

    /// <summary>
    /// Quotes stand around a value and nowhere else, plain spaces part the words, and only the last value may be
    /// missing. After a quote the next word may follow at once; after anything else it may not.
    /// </summary>
    private static readonly Regex StartTag = Pattern(
        $"<{Word}(?:{SpaceOrSlash}(?:{SpaceOrSlash}|{Word}{Is}{InQuotes}|{Word}(?:{Is}{WithoutQuotes})?{SpaceOrSlash})*(?:{Word}(?:{Is}(?:{WithoutQuotes})?)?)?)?>");

    private static readonly Regex EndTag = Pattern($"</{Word}{SpaceOrSlash}*>");
    private static readonly Regex Name = Pattern(Word);

    /// <summary>A tag that is its name alone, as the words of a style may name one: it holds no address, and is closed where it stands.</summary>
    private static readonly Regex NamedTag = new("^</?[a-zA-Z][a-zA-Z0-9:._-]*>", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private readonly List<Unclear> _found = [];
    private readonly Dictionary<int, (int From, int To)> _contents = [];

    /// <summary>The style and the noscript that wait for their end: where the tag starts, and where it ends.</summary>
    private readonly Dictionary<string, (int Tag, int From)> _open = new(StringComparer.Ordinal);

    /// <summary>The element that holds words only, title or style, while its words are read.</summary>
    private string _inside = string.Empty;

    /// <summary>What programs could cut in another place, in the order it is written.</summary>
    public IReadOnlyList<Unclear> Found => _found;

    /// <summary>What stands between a style or a noscript and its end tag, by the place its own tag starts.</summary>
    public IReadOnlyDictionary<int, (int From, int To)> Contents => _contents;

    /// <summary>Looks at the next thing the parser cut out of the part, and where it stands.</summary>
    public void Read(HtmlToken token, TextRange range)
    {
        var (from, to) = (range.Start.Index, range.End.Index);
        if (to > part.Length)
        {
            // Something is left open, which the parser says of the whole part.
            return;
        }

        switch (token.Type)
        {
            case HtmlTokenType.StartTag:
                ReadStartTag((HtmlTagToken)token, from, to);
                break;

            case HtmlTokenType.EndTag:
                ReadEndTag((HtmlTagToken)token, from, to);
                break;

            case HtmlTokenType.Doctype when Signs(from + 1, to).Any():
                Add("<", "!DOCTYPE", from, to, "<!DOCTYPE html>");
                break;

            // A style is read as a whole, at its end.
            case HtmlTokenType.Character when _inside != "style":
                foreach (var sign in Signs(from, to))
                {
                    Add("<", _inside, sign, sign + 1, "&lt;");
                }

                break;
        }
    }

    private static Regex Pattern(string pattern) => new($@"^{pattern}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private void ReadStartTag(HtmlTagToken tag, int from, int to)
    {
        _inside = tag.Name is "title" or "style" ? tag.Name : string.Empty;
        if (tag.Name is "style" or "noscript")
        {
            _open[tag.Name] = (from, to);
        }

        if (!StartTag.IsMatch(part.AsSpan(from, to - from)) || Signs(from + 1, to).Any())
        {
            Add("<", tag.Name, from, to, Plain(tag));
        }
    }

    private void ReadEndTag(HtmlTagToken tag, int from, int to)
    {
        _inside = string.Empty;
        if (_open.Remove(tag.Name, out var start))
        {
            _contents[start.Tag] = (start.From, from);
            if (tag.Name == "style")
            {
                ReadStyle(start.From, from);
            }
        }

        if (!EndTag.IsMatch(part.AsSpan(from, to - from)))
        {
            Add("</", tag.Name, from, to, Name.IsMatch(tag.Name) ? $"</{tag.Name}>" : string.Empty);
        }
    }

    /// <summary>An office program writes its styles in a comment, which is fine when it ends before the style does.</summary>
    private void ReadStyle(int from, int to)
    {
        var lastEnd = from + part.AsSpan(from, to - from).LastIndexOf(CommentEnd);
        foreach (var sign in Signs(from, to).Where(sign => !NamedTag.IsMatch(part.AsSpan(sign, to - sign))))
        {
            var length = part.AsSpan(sign, to - sign).StartsWith(CommentStart, StringComparison.Ordinal) ? CommentStart.Length : 1;
            if (length == 1 || lastEnd < sign + length)
            {
                Add("<", "style", sign, sign + length, " ");
            }
        }
    }

    /// <summary>Every &lt; that a program could take for the start of something: all but one before a space, a line, a digit or =.</summary>
    private IEnumerable<int> Signs(int from, int to)
    {
        for (var at = part.IndexOf('<', from, to - from); at >= 0; at = part.IndexOf('<', at + 1, to - at - 1))
        {
            var next = at + 1 < part.Length ? part[at + 1] : '\0';
            if (next is not (' ' or '\t' or '\r' or '\n' or '=') && !char.IsAsciiDigit(next))
            {
                yield return at;
            }
        }
    }

    /// <summary>The tag as the parser reads it, written so that all programs read it so.</summary>
    private static string Plain(HtmlTagToken tag)
    {
        if (!Name.IsMatch(tag.Name))
        {
            return string.Empty;
        }

        var written = new StringBuilder("<").Append(tag.Name);
        foreach (var attribute in tag.Attributes.Where(attribute => Name.IsMatch(attribute.Name)))
        {
            var value = attribute.Value.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;");
            written.Append(' ').Append(attribute.Name).Append("=\"").Append(value).Append('"');
        }

        return written.Append(tag.IsSelfClosing ? " />" : ">").ToString();
    }

    private void Add(string start, string name, int from, int to, string text) => _found.Add(new Unclear(start, name, new Edit(from, to, text)));

    /// <summary>One tag, or one &lt;, that programs could cut in another place.</summary>
    /// <param name="Start">How it starts: &lt; or &lt;/.</param>
    /// <param name="Name">The name of the tag, or of the element whose words it stands in. Empty in the text.</param>
    /// <param name="Edit">Writes it so that they cannot.</param>
    public readonly record struct Unclear(string Start, string Name, Edit Edit);
}
