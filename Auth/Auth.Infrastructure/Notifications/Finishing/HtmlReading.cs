using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Auth.Infrastructure.Notifications.Finishing;

/// <summary>One thing in a message that could carry part of it to another site: where it stands, and the site when one was written.</summary>
internal sealed record Violation(string Place, string Host);

/// <summary>
/// One reading of a finished message, with the values still hidden behind their markers. It finds every value
/// that stands anywhere but in its place, and everything the message would load from another site but an
/// ordinary image.
/// </summary>
/// <remarks>
/// <para>
/// A value has two places. One is the text a person reads, where nothing joins it to an address. The other,
/// for a link only, is the start of the address of a link. Every marker carries a number, so one that the
/// parser drops, in a comment or in an attribute written twice, is noticed as well.
/// </para>
/// <para>
/// What may come from another site is a list of what is allowed, not of what is not: an attribute nobody has
/// heard of is refused with the rest. And a tag whose content is words for one mail program and markup for
/// another is refused whatever it holds, because no single reading of it is the right one.
/// </para>
/// </remarks>
internal sealed partial class HtmlReading
{
    /// <summary>What opens another document, runs, or changes what the links of the message mean.</summary>
    private static readonly string[] OtherDocuments =
        ["iframe", "frame", "frameset", "object", "embed", "applet", "template", "base", "link", "script"];

    /// <summary>
    /// What the HTML standard switches its way of reading at, and select, where the standard itself changed:
    /// one program drops the tags inside it and another keeps them.
    /// </summary>
    private static readonly string[] ReadInTwoWays =
        ["svg", "math", "noscript", "noframes", "noembed", "textarea", "xmp", "plaintext", "select"];

    private static readonly HashSet<string> Refused = new([.. OtherDocuments, .. ReadInTwoWays], StringComparer.OrdinalIgnoreCase);

    /// <summary>The elements that start a line of their own: the text before one is not joined to the text in it.</summary>
    private static readonly HashSet<string> Lines = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "blockquote", "body", "br", "caption", "center", "dd", "details", "dialog", "dir", "div", "dl", "dt",
        "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "head", "header", "hgroup", "hr", "legend",
        "li", "main", "menu", "nav", "ol", "option", "p", "pre", "search", "section", "summary", "table", "tbody", "td", "tfoot", "th",
        "thead", "title", "tr", "ul",
    };

    private readonly string _html;
    private readonly MessageSecrets _secrets;
    private readonly OutsideAddresses _addresses;
    private readonly WrittenText _written;
    private readonly Dictionary<string, MessageSecrets.Occurrence> _values;
    private readonly HashSet<string> _placed = new(StringComparer.Ordinal);
    private readonly List<Violation> _violations = [];
    private readonly List<Edit> _edits = [];
    private readonly HashSet<string> _withoutPosition = new(StringComparer.Ordinal);

    /// <summary>The text a person reads, and the same with what only Outlook reads.</summary>
    private readonly StringBuilder _text = new();
    private readonly StringBuilder _outlookText = new();

    /// <summary>Where the search for the next comment starts: the parser gives no position for one.</summary>
    private int _comment;

    private bool _shown;

    /// <param name="html">The message with numbered markers, and with one kind of line ending.</param>
    /// <param name="secrets">The values and their markers.</param>
    /// <param name="addresses">Says which address is another site's.</param>
    /// <param name="written">The template and the layout the message was made of.</param>
    public HtmlReading(string html, MessageSecrets secrets, OutsideAddresses addresses, WrittenText written)
    {
        _html = html;
        _secrets = secrets;
        _addresses = addresses;
        _written = written;
        _values = secrets.Find(html).ToDictionary(value => value.Number, StringComparer.Ordinal);

        if (!Read(html, 0, inOutlook: false))
        {
            Report("<...", null, []);
        }

        ReadText(_text.ToString(), isShown: true);
        if (_outlookText.Length != _text.Length)
        {
            ReadText(_outlookText.ToString(), isShown: false);
        }

        FindTheRest();
        MissesTheValues = secrets.All.Count > 0 && !_shown;
        if (MissesTheValues)
        {
            Report(NameOf(secrets.All[0]), null, []);
        }
    }

    public IReadOnlyList<Violation> Violations => _violations;

    /// <summary>The message was given a code or a link, and shows none of them.</summary>
    public bool MissesTheValues { get; }

    /// <summary>The message without what was found. This is a cut, not a check: the caller reads the result again.</summary>
    public string Mend() => _secrets.WithoutNumbers(Edit.Apply(_html, _edits));

    public static string NameOf(MessageSecrets.Secret secret) => $"{{{{ {secret.Name} }}}}";

    [GeneratedRegex(@"^\s*\[if[^\]]*\]>(?<inside>.*)<!\[endif\]\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex OutlookComment();

    /// <summary>The marks around what every program but Outlook reads: the content itself is outside the comment.</summary>
    [GeneratedRegex(@"^\s*(?:\[if[^\]]*\](?:>\s*(?:<!(?:--)?\s*)?)?|(?:<!)?\[endif\])\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OutlookMark();

    [GeneratedRegex(@"^\s*\[if", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OutlookStart();

    /// <summary>
    /// Reads the message, or what is inside a comment for Outlook, and says whether every tag, quote and comment
    /// in it is closed: one that is not would take in whatever comes after it.
    /// </summary>
    private bool Read(string part, int offset, bool inOutlook)
    {
        // A stack of our own: a message can nest deeper than a call can.
        var waiting = new Stack<(INode Node, bool IsUnread, bool IsDone)>();
        waiting.Push((Parse(part, out var closes), false, false));
        while (waiting.TryPop(out var next))
        {
            var (node, isUnread, isDone) = next;
            switch (node)
            {
                case IElement when isDone:
                    AddText("\n", inOutlook);
                    continue;

                case IElement element:
                    var open = element.SourceReference?.Position.Index is >= 0 and var index ? offset + index : -1;
                    if (!ReadElement(element, open, inOutlook))
                    {
                        continue;
                    }

                    isUnread |= element.LocalName is "title" or "option";
                    // The parser adds a body of its own around what is inside a comment: that is no line.
                    if (open >= 0 && Lines.Contains(element.LocalName))
                    {
                        AddText("\n", inOutlook);
                        waiting.Push((element, isUnread, true));
                    }

                    break;

                case IText text when isUnread:
                    foreach (var value in _secrets.Find(text.Data))
                    {
                        Report($"<{_written.Name(text.ParentElement!.LocalName)}>", null, Without(value));
                    }

                    continue;

                case IText text:
                    AddText(text.Data, inOutlook);
                    continue;

                case ICharacterData comment:
                    ReadComment(comment.Data, inOutlook);
                    continue;
            }

            for (var i = node.ChildNodes.Length - 1; i >= 0; i--)
            {
                waiting.Push((node.ChildNodes[i], isUnread, false));
            }
        }

        return closes;
    }

    /// <summary>Parses the part with one more tag after it, which is read as a tag only when all before it is closed.</summary>
    private static INode Parse(string part, out bool closes)
    {
        var last = false;
        var document = new HtmlParser(new HtmlParserOptions
        {
            IsKeepingSourceReferences = true,
            OnCreated = (_, position) => last |= position.Index == part.Length,
        }).ParseDocument(part + "<i>");
        closes = last;
        return document;
    }

    /// <summary>Reads the tag and what it says of itself. False when what is inside is not to be read.</summary>
    private bool ReadElement(IElement element, int open, bool inOutlook)
    {
        var tag = element.LocalName;
        if (Refused.Contains(tag))
        {
            // The parser gives no position for svg and math: the first of them takes the others with it.
            Report($"<{tag}>", null, open >= 0 ? Edit.OfElement(_html, open, tag) : _withoutPosition.Add(tag) ? Edit.OfElements(_html, tag) : []);
            return false;
        }

        if (tag == "meta" && string.Equals(element.GetAttribute("http-equiv")?.Trim(), "refresh", StringComparison.OrdinalIgnoreCase))
        {
            Report("<meta http-equiv>", null, Edit.OfElement(_html, open, tag));
            return false;
        }

        foreach (var attribute in element.Attributes)
        {
            ReadAttribute(element, attribute.Name, attribute.Value, open, inOutlook);
        }

        if (tag == "style")
        {
            ReadStyle(element.TextContent, "<style>", clean => Edit.OfStyle(_html, open, clean));
            return false;
        }

        if (tag == "title" && Edit.ContentOf(_html, open, tag) is { } title && _html[title.From..title.To].Contains('<'))
        {
            Report("<title>", null, Edit.OfElement(_html, open, tag));
            return false;
        }

        return true;
    }

    private void ReadAttribute(IElement element, string name, string value, int open, bool inOutlook)
    {
        var tag = element.LocalName;
        var place = $"<{_written.Name(tag)} {_written.Name(name)}>";
        if (name == "style")
        {
            ReadStyle(value, place, clean => Edit.OfAttribute(_html, open, name, clean(value).Replace("&", "&amp;").Replace("\"", "&quot;")));
            return;
        }

        var plain = OutsideAddresses.Plain(value);
        var isImage = tag == "img" && name == "src";
        var isLink = name == "href" && (tag is "a" or "area" || (inOutlook && tag.StartsWith("v:", StringComparison.Ordinal)));
        var host = _addresses.HostIn(plain, mayHoldImageData: isImage);
        if (_secrets.Find(plain).ToList() is { Count: > 0 } values)
        {
            if (isLink && values is [{ From: 0, Secret.IsLink: true }])
            {
                _placed.Add(values[0].Number);
                _shown |= !inOutlook;
                return;
            }

            Report(place, host, Edit.OfAttribute(_html, open, name));
            return;
        }

        if (host is null || isLink || name is "alt" or "title" || name.StartsWith("xmlns", StringComparison.Ordinal))
        {
            return;
        }

        if (!isImage)
        {
            Report(place, host, Edit.OfAttribute(_html, open, name));
        }
        else if (element.HasAttribute("loading"))
        {
            // Loaded when it is seen, and a style can say when that is. Without this it is an ordinary image.
            Report("<img loading>", host, Edit.OfAttribute(_html, open, "loading"));
        }
    }

    private void ReadStyle(string css, string place, Func<Func<string, string>, IEnumerable<Edit>> rewrite)
    {
        var host = _addresses.HostInStyle(css);
        if (host is not null || HoldsAValue(OutsideAddresses.PlainStyle(css)))
        {
            Report(place, host, rewrite(text => _addresses.Clean(text, HoldsAValue)));
        }
    }

    private bool HoldsAValue(string text) => _secrets.Find(text).Any();

    private void ReadComment(string data, bool inOutlook)
    {
        var isForOutlook = OutlookStart().IsMatch(data);
        if (OutlookMark().IsMatch(data) || (!isForOutlook && !data.Contains('<')))
        {
            return;
        }

        var at = _html.IndexOf(data, _comment, StringComparison.Ordinal);
        bool closes;
        if (OutlookComment().Match(data) is { Success: true } comment && at >= 0)
        {
            _comment = at;
            var inside = comment.Groups["inside"];
            closes = Read(inside.Value, at + inside.Index, inOutlook: true);
        }
        else
        {
            // Nobody reads an ordinary comment, but programs differ on where one ends. One that leaves a tag
            // open would take in what comes after it, for a program that ends it earlier.
            _ = Parse(data, out closes);
            closes &= !isForOutlook;
        }

        _comment = Math.Max(_comment, at + data.Length);
        if (!closes)
        {
            Report("<!-- -->", null, Edit.OfComment(_html, at, data.Length));
        }
    }

    private void AddText(string text, bool inOutlook)
    {
        _outlookText.Append(text);
        if (!inOutlook)
        {
            _text.Append(text);
        }
    }

    private void ReadText(string text, bool isShown)
    {
        var values = _secrets.Find(text).ToList();
        var isNew = values.Select(value => _placed.Add(value.Number)).ToList();
        _shown |= isShown && values.Count > 0;
        foreach (var (value, host) in JoinedText.In(text, values))
        {
            var written = _values[value.Number];
            Report(NameOf(value.Secret), host, [new(written.From, written.From, " "), new(written.To, written.To, " ")]);
        }
    }

    /// <summary>The values that were found nowhere: the parser dropped them, or they stand where nothing is read.</summary>
    private void FindTheRest()
    {
        var cuts = _edits.OrderBy(edit => edit.From).ToList();
        var (next, reach) = (0, 0);
        foreach (var value in _values.Values.OrderBy(value => value.From))
        {
            for (; next < cuts.Count && cuts[next].From <= value.From; next++)
            {
                reach = Math.Max(reach, cuts[next].To);
            }

            // What goes with something else was reported with it.
            if (reach < value.To && !_placed.Contains(value.Number))
            {
                Report(NameOf(value.Secret), null, Without(value));
            }
        }
    }

    private IEnumerable<Edit> Without(MessageSecrets.Occurrence value) =>
        _values.TryGetValue(value.Number, out var written) ? [new Edit(written.From, written.To, string.Empty)] : [];

    private void Report(string place, string? host, IEnumerable<Edit> edits)
    {
        _violations.Add(new Violation(place, _written.Host(host)));
        _edits.AddRange(edits);
    }
}
