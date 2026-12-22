using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Auth.Infrastructure.Notifications.Finishing;

/// <summary>One thing in a message that could carry part of it to another site.</summary>
/// <remarks>
/// A message can have thousands, and only the first is told. The names in it are looked up in what an
/// administrator wrote, which can be long, so that waits until somebody asks.
/// </remarks>
internal sealed class Violation(Func<string> place, Func<string> host)
{
    public Violation(string place)
        : this(() => place, () => string.Empty)
    {
    }

    /// <summary>Where it stands.</summary>
    public string Place => place();

    /// <summary>The site, empty when none was written.</summary>
    public string Host => host();
}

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
        ["iframe", "frameset", "object", "embed", "applet", "template", "base", "link", "script"];

    /// <summary>
    /// What the HTML standard switches its way of reading at, and select, where the standard itself changed:
    /// one program drops the tags inside it and another keeps them.
    /// </summary>
    private static readonly string[] ReadInTwoWays =
        ["svg", "math", "noscript", "noframes", "noembed", "textarea", "xmp", "plaintext", "select"];

    private static readonly HashSet<string> Refused = new([.. OtherDocuments, .. ReadInTwoWays], StringComparer.OrdinalIgnoreCase);

    private readonly string _html;
    private readonly WrittenTags _tags;
    private readonly MarkupParser _parser = new();
    private readonly MessageSecrets _secrets;
    private readonly OutsideAddresses _addresses;
    private readonly WrittenText _written;
    private readonly Dictionary<string, MessageSecrets.Occurrence> _values;
    private readonly HashSet<string> _placed = new(StringComparer.Ordinal);
    private readonly List<Violation> _violations = [];
    private readonly List<Edit> _edits = [];

    /// <summary>What writes the message so that every program cuts it in the same places.</summary>
    private readonly List<Edit> _clarifying = [];

    /// <summary>What stands in each style and noscript, by the place its tag starts.</summary>
    private readonly Dictionary<int, (int From, int To)> _contents = [];
    private readonly HashSet<string> _withoutPosition = new(StringComparer.Ordinal);

    /// <summary>The text a person reads, and the same with what only Outlook reads.</summary>
    private readonly ShownText _text = new();
    private readonly ShownText _outlookText = new();

    /// <summary>Counts the elements and the texts as they come, so that each has its place.</summary>
    private int _order;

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
        _tags = new WrittenTags(html);
        _secrets = secrets;
        _addresses = addresses;
        _written = written;
        _values = secrets.Find(html).ToDictionary(value => value.Number, StringComparer.Ordinal);

        if (!Read(html, 0, new ShownText.Container(0), inOutlook: false))
        {
            Report("<...", []);
        }

        ReadText(_text, isShown: true);
        if (_outlookText.Text.Length != _text.Text.Length)
        {
            ReadText(_outlookText, isShown: false);
        }

        FindTheRest();
        MissesTheValues = secrets.All.Count > 0 && !_shown;
        if (MissesTheValues)
        {
            Report(NameOf(secrets.All[0]), []);
        }
    }

    public IReadOnlyList<Violation> Violations => _violations;

    /// <summary>The message asks for more than the parser makes, so only a part of it was read. It has a violation as well.</summary>
    public bool IsTooComplex { get; private set; }

    /// <summary>The message was given a code or a link, and shows none of them.</summary>
    public bool MissesTheValues { get; }

    /// <summary>
    /// The same message with each tag, and each &lt; in the words, written so that every program cuts it in the
    /// same place. Null when it is written so. Mending comes after this: it cuts at the tags.
    /// </summary>
    public string? Clarify() => _clarifying.Count == 0 ? null : _secrets.WithoutNumbers(Edit.Apply(_html, _clarifying));

    /// <summary>The message without what was found. This is a cut, not a check: the caller reads the result again.</summary>
    public string Mend() => _secrets.WithoutNumbers(Edit.Apply(_html, _edits));

    public static string NameOf(MessageSecrets.Secret secret) => $"{{{{ {secret.Name} }}}}";

    [GeneratedRegex(@"^\s*\[if[^\]<]*\]>(?<inside>.*)<!\[endif\]\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex OutlookComment();

    /// <summary>The marks around what every program but Outlook reads: the content itself is outside the comment.</summary>
    [GeneratedRegex(@"^\s*(?:\[if[^\]<]*\](?:>(?>\s*)(?:<!(?:--)?(?>\s*))?)?|(?:<!)?\[endif\])\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OutlookMark();

    [GeneratedRegex(@"^\s*\[if", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OutlookStart();

    /// <summary>An address that runs a script instead of opening a page, or holds the page itself.</summary>
    [GeneratedRegex(@"^(?:javascript|vbscript|data):", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScriptAddress();

    /// <summary>
    /// Reads the message, or what is inside a comment for Outlook, and says whether every tag, quote and comment
    /// in it is closed: one that is not would take in whatever comes after it.
    /// </summary>
    /// <param name="part">The message, or the inside of the comment.</param>
    /// <param name="offset">Where the part starts in the message.</param>
    /// <param name="around">What the part stands in.</param>
    /// <param name="inOutlook">Whether only Outlook reads it.</param>
    private bool Read(string part, int offset, ShownText.Container around, bool inOutlook)
    {
        if (_parser.Parse(part) is not { } markup)
        {
            IsTooComplex = true;
            Report("too much markup", []);

            // Whether it is closed is not known, and says nothing more: the message goes out without its HTML.
            return true;
        }

        foreach (var (tag, content) in markup.Contents)
        {
            _contents[offset + tag] = (offset + content.From, offset + content.To);
        }

        // A stack of our own: a message can nest deeper than a call can.
        var waiting = new Stack<(INode Node, ShownText.Container Container, bool IsUnread, bool IsDone)>();
        waiting.Push((markup.Document, around, false, false));
        while (waiting.TryPop(out var next))
        {
            var (node, container, isUnread, isDone) = next;
            switch (node)
            {
                case IElement element when isDone:
                    container.End = ++_order;
                    AddLine(element, inOutlook);

                    continue;

                case IElement element:
                    var open = element.SourceReference?.Position.Index is >= 0 and var index ? offset + index : -1;
                    if (!ReadElement(element, open, inOutlook))
                    {
                        continue;
                    }

                    isUnread |= element.LocalName is "title" or "option";
                    container = new ShownText.Container(++_order);
                    waiting.Push((element, container, isUnread, true));
                    AddLine(element, inOutlook);

                    break;

                case IText text when isUnread:
                    foreach (var value in _secrets.Find(text.Data))
                    {
                        Report(() => $"<{_written.Name(text.ParentElement!.LocalName)}>", null, Without(value));
                    }

                    continue;

                case IText text:
                    AddText(text.Data, container, inOutlook);
                    continue;

                case ICharacterData comment:
                    ReadComment(comment.Data, container, inOutlook);
                    continue;
            }

            for (var i = node.ChildNodes.Length - 1; i >= 0; i--)
            {
                waiting.Push((node.ChildNodes[i], container, isUnread, false));
            }
        }

        foreach (var (start, name, edit) in markup.Unclear)
        {
            _violations.Add(new Violation(() => name.Length == 0 ? start : $"{start}{_written.Name(name)}>", () => string.Empty));
            _clarifying.Add(edit with { From = offset + edit.From, To = offset + edit.To });
        }

        return markup.IsClosed;
    }

    /// <summary>Reads the tag and what it says of itself. False when what is inside is not to be read.</summary>
    private bool ReadElement(IElement element, int open, bool inOutlook)
    {
        var tag = element.LocalName;
        if (Refused.Contains(tag) && !(inOutlook && IsPlainNoScript(open, tag)))
        {
            // The parser gives no position for svg and math: the first of them takes the others with it.
            Report($"<{tag}>", open >= 0 ? _tags.OfElement(open, tag) : _withoutPosition.Add(tag) ? _tags.OfElements(tag) : []);
            return false;
        }

        if (tag == "meta" && string.Equals(element.GetAttribute("http-equiv")?.Trim(), "refresh", StringComparison.OrdinalIgnoreCase))
        {
            Report("<meta http-equiv>", _tags.OfElement(open, tag));
            return false;
        }

        foreach (var attribute in element.Attributes)
        {
            ReadAttribute(element, attribute.Name, attribute.Value, open, inOutlook);
        }

        if (tag == "style")
        {
            ReadStyle(element.TextContent, () => "<style>", clean => _contents.TryGetValue(open, out var css)
                ? [new Edit(css.From, css.To, clean(_html[css.From..css.To]))]
                : []);
            return false;
        }

        return true;
    }

    /// <summary>
    /// The part that design tools write for Outlook in the head of a message. With no quote, no = and no
    /// comment in it, every program ends it at the same place, and no attribute in it can name anything.
    /// </summary>
    private bool IsPlainNoScript(int open, string tag) =>
        tag == "noscript" && _contents.TryGetValue(open, out var inside)
        && _html.AsSpan(open, inside.To - open) is var written
        && written.IndexOfAny("=\"'") < 0 && !written.Contains("<!", StringComparison.Ordinal);

    private void ReadAttribute(IElement element, string name, string value, int open, bool inOutlook)
    {
        var tag = element.LocalName;
        string Place() => $"<{_written.Name(tag)} {_written.Name(name)}>";
        if (name == "style")
        {
            ReadStyle(value, Place, clean => _tags.OfAttribute(open, name, clean(value).Replace("&", "&amp;").Replace("\"", "&quot;")));
            return;
        }

        var plain = OutsideAddresses.Plain(value);
        var isImage = tag == "img" && name == "src";
        var isLink = name == "href" && (tag is "a" or "area" || (inOutlook && tag.StartsWith("v:", StringComparison.Ordinal)));
        if (name.StartsWith("on", StringComparison.Ordinal) || (!isImage && ScriptAddress().IsMatch(plain)))
        {
            Report(Place, null, _tags.OfAttribute(open, name));
            return;
        }

        var host = _addresses.HostIn(plain, mayHoldImageData: isImage);
        if (_secrets.Find(plain).ToList() is { Count: > 0 } values)
        {
            if (isLink && values is [{ From: 0, Secret.IsLink: true }])
            {
                _placed.Add(values[0].Number);
                _shown |= !inOutlook;
                return;
            }

            Report(Place, host, _tags.OfAttribute(open, name));
            return;
        }

        if (host is null || isLink || name is "alt" or "title" || name.StartsWith("aria-", StringComparison.Ordinal) || name.StartsWith("xmlns", StringComparison.Ordinal))
        {
            return;
        }

        if (!isImage)
        {
            Report(Place, host, _tags.OfAttribute(open, name));
        }
        else if (element.HasAttribute("loading"))
        {
            // Loaded when it is seen, and a style can say when that is. Without this it is an ordinary image.
            Report(() => "<img loading>", host, _tags.OfAttribute(open, "loading"));
        }
    }

    private void ReadStyle(string css, Func<string> place, Func<Func<string, string>, IEnumerable<Edit>> rewrite)
    {
        var host = _addresses.HostInStyle(css);
        if (host is not null || HoldsAValue(OutsideAddresses.PlainStyle(css)))
        {
            Report(place, host, rewrite(text => _addresses.Clean(text, HoldsAValue)));
        }
    }

    private bool HoldsAValue(string text) => _secrets.Find(text).Any();

    private void ReadComment(string data, ShownText.Container container, bool inOutlook)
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
            closes = Read(inside.Value, at + inside.Index, container, inOutlook: true);
        }
        else
        {
            // Nobody reads an ordinary comment, but programs differ on where one ends. One that leaves a tag
            // open, or that they cut in other places, would take in what comes after it for some of them.
            closes = !isForOutlook && _parser.Parse(data) is { IsClosed: true, Unclear.Count: 0 };
        }

        _comment = Math.Max(_comment, at + data.Length);
        if (!closes)
        {
            Report("<!-- -->", _tags.OfComment(at, data.Length));
        }
    }

    private void AddText(string text, ShownText.Container container, bool inOutlook)
    {
        _outlookText.Add(text, container, ++_order);
        if (!inOutlook)
        {
            _text.Add(text, container, _order);
        }
    }

    private void AddLine(IElement element, bool inOutlook)
    {
        // The parser adds a body of its own around what is inside a comment, which has no place in the message: that is no line.
        if (element.SourceReference?.Position.Index is not >= 0 || !ShownText.HasItsLine(element))
        {
            return;
        }

        _outlookText.AddLine();
        if (!inOutlook)
        {
            _text.AddLine();
        }
    }

    private void ReadText(ShownText text, bool isShown)
    {
        var values = _secrets.Find(text.Text).ToList();
        _placed.UnionWith(values.Select(value => value.Number));
        _shown |= isShown && values.Count > 0;
        foreach (var joined in text.FindJoined(values))
        {
            var written = _values[joined.Value.Number];
            _violations.Add(new Violation(() => NameOf(joined.Value.Secret), () => _written.Host(text.HostOf(joined))));
            _edits.AddRange(joined.IsEnclosed
                ? Without(joined.Value)
                : [new(written.From, written.From, "&nbsp;"), new(written.To, written.To, "&nbsp;")]);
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
                Report(NameOf(value.Secret), Without(value));
            }
        }
    }

    private IEnumerable<Edit> Without(MessageSecrets.Occurrence value) =>
        _values.TryGetValue(value.Number, out var written) ? [new Edit(written.From, written.To, string.Empty)] : [];

    private void Report(string place, IEnumerable<Edit> edits) => Report(() => place, null, edits);

    private void Report(Func<string> place, string? host, IEnumerable<Edit> edits)
    {
        _violations.Add(new Violation(place, () => _written.Host(host)));
        _edits.AddRange(edits);
    }
}
