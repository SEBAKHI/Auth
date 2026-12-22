using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Auth.Infrastructure.Notifications.Finishing;

/// <summary>
/// The text of a message in the order it is written, and which values in it are joined to what a mail program
/// would turn into an address, and so make part of a link.
/// </summary>
/// <remarks>
/// A space keeps a value apart when it stands in an element that holds the value as well: another element can be
/// hidden, and its space with it. A line does unless the element that starts it changes that in its own style.
/// No style sheet is read for this. What one can still bring together loads nothing by itself: a person would
/// have to open an address that the message shows.
/// </remarks>
internal sealed partial class ShownText
{
    /// <summary>The characters the start of an address has at most: url:https:</summary>
    private const int AddressStartLength = 12;

    /// <summary>The elements that start a line of their own: the text before one is not joined to the text in it.</summary>
    private static readonly HashSet<string> Lines = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "blockquote", "body", "br", "caption", "center", "dd", "details", "dir", "div", "dl", "dt", "fieldset",
        "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hgroup", "hr", "legend", "li", "main", "menu",
        "nav", "ol", "p", "pre", "section", "summary", "table", "tbody", "td", "tfoot", "th", "thead", "tr", "ul",
    };

    /// <summary>The whole message: what stands in it by itself is in the same element as every value.</summary>
    private static readonly Container Message = new(0);

    private static readonly Regex Name = new(
        @"(?:[\p{L}\p{N}\-]+\.)+[\p{L}\p{N}\-]+", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private readonly StringBuilder _written = new();

    // Where each piece of text starts, and its place among the elements of the message.
    private readonly List<int> _pieces = [];
    private readonly List<int> _orders = [];

    // Where each space stands, and what in.
    private readonly List<int> _spaces = [];
    private readonly List<Container> _containers = [];

    // Read once for the whole text, however many values are in it.
    private readonly Lazy<string> _text;
    private readonly Lazy<List<int>> _addresses;
    private readonly Lazy<List<(int From, int To)>> _enclosed;

    public ShownText()
    {
        _text = new(_written.ToString);
        _addresses = new(() => [.. Address().Matches(Text).Select(match => match.Index)]);
        _enclosed = new(FindEnclosed);
    }

    /// <summary>The whole text, once all of it is added, without the characters that take no room in it.</summary>
    public string Text => _text.Value;

    [GeneratedRegex(@"//|@|[\p{L}\p{N}\-]\.[\p{L}\p{N}]", RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    /// <summary>How an address starts that a mail program reads up to its closing sign, over the spaces in it.</summary>
    [GeneratedRegex(@"^(?:url:)?(?:https?:|ftp:|mailto:|//|www\.)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddressStart();

    /// <summary>What a style says about whether the element is shown, and on a line of its own.</summary>
    [GeneratedRegex(@"(?<![\w\-])(?<name>all|display|visibility)(?>\s*):(?<value>[^;!]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LineStyle();

    /// <summary>A plain text: every space and every line in it is seen.</summary>
    public static ShownText Of(string text)
    {
        var plain = new ShownText();
        plain.Add(text, Message, 1);
        return plain;
    }

    /// <summary>Adds the text that stands in an element.</summary>
    /// <param name="order">Where it stands among the elements and texts of the message.</param>
    public void Add(string text, Container container, int order)
    {
        var start = _written.Length;
        foreach (var c in text.Where(TakesRoom))
        {
            if (char.IsWhiteSpace(c) && (c is '\t' or '\n' or '\r' || !char.IsControl(c)))
            {
                _spaces.Add(_written.Length);
                _containers.Add(container);
            }

            _written.Append(c);
        }

        if (_written.Length > start)
        {
            _pieces.Add(start);
            _orders.Add(order);
        }
    }

    public void AddLine() => Add("\n", Message, 0);

    /// <summary>Whether what stands before the element, or after it, is on another line than what stands in it.</summary>
    public static bool HasItsLine(IElement element) =>
        Lines.Contains(element.LocalName)
        && !element.HasAttribute("hidden")
        && LineStyle().Matches(OutsideAddresses.PlainStyle(OutsideAddresses.WithoutComments(element.GetAttribute("style") ?? string.Empty)))
            .All(style => KeepsItsLine(element, style.Groups["name"].Value.ToLowerInvariant(), style.Groups["value"].Value.Trim().ToLowerInvariant()));

    /// <summary>The values that are joined to an address, in the order they stand in the text.</summary>
    public IEnumerable<Joined> FindJoined(IEnumerable<MessageSecrets.Occurrence> values)
    {
        foreach (var value in values)
        {
            if (_enclosed.Value.FindIndex(address => address.From < value.From && value.To <= address.To) is >= 0 and var at)
            {
                yield return new Joined(value, _enclosed.Value[at].From, value.From, IsEnclosed: true);
            }
            else if (WordAround(value) is var (from, to) && First(_addresses.Value, from) is var address
                && address < _addresses.Value.Count && _addresses.Value[address] < to)
            {
                yield return new Joined(value, from, to, IsEnclosed: false);
            }
        }
    }

    /// <summary>The first name of a host in what the value is joined to, empty when there is none.</summary>
    public string HostOf(Joined joined) => Name.Match(Text[joined.From..joined.To]).Value;

    private static bool KeepsItsLine(IElement element, string name, string value) => (name, value) switch
    {
        ("display", "block" or "flex" or "flow-root" or "grid" or "list-item" or "table") or ("visibility", "visible") => true,
        ("display", _) => value.StartsWith("table-", StringComparison.Ordinal) && element.LocalName is "tbody" or "td" or "tfoot" or "th" or "thead" or "tr",
        _ => false,
    };

    /// <summary>
    /// The addresses between &lt; and &gt;, or between quotes: there a program takes everything up to the closing
    /// sign as one address, and drops the spaces.
    /// </summary>
    private List<(int From, int To)> FindEnclosed()
    {
        var found = new List<(int From, int To)>();
        for (var from = Text.AsSpan().IndexOfAny('<', '"'); from >= 0;)
        {
            if (AddressStart().IsMatch(StartAfter(from)) && Text.IndexOf(Text[from] == '<' ? '>' : '"', from + 1) is >= 0 and var to)
            {
                found.Add((from, to));
            }

            var next = Text.AsSpan(from + 1).IndexOfAny('<', '"');
            from = next < 0 ? -1 : from + 1 + next;
        }

        return found;
    }

    /// <summary>The first characters after a place, without the spaces between them.</summary>
    private string StartAfter(int at)
    {
        var start = new StringBuilder(AddressStartLength);
        while (++at < Text.Length && start.Length < AddressStartLength)
        {
            if (!char.IsWhiteSpace(Text[at]))
            {
                start.Append(Text[at]);
            }
        }

        return start.ToString();
    }

    /// <summary>What no space keeps apart from the value, on both sides of it.</summary>
    private (int From, int To) WordAround(MessageSecrets.Occurrence value)
    {
        var order = _orders[First(_pieces, value.From + 1) - 1];
        var after = First(_spaces, value.From);
        var before = after - 1;
        while (before >= 0 && !_containers[before].Holds(order))
        {
            before--;
        }

        while (after < _spaces.Count && !_containers[after].Holds(order))
        {
            after++;
        }

        return (before < 0 ? 0 : _spaces[before] + 1, after == _spaces.Count ? Text.Length : _spaces[after]);
    }

    /// <summary>The number of the first place that is not before the given one.</summary>
    private static int First(List<int> places, int at)
    {
        var found = places.BinarySearch(at);
        return found < 0 ? ~found : found;
    }

    private static bool TakesRoom(char c) => char.IsAscii(c) || char.GetUnicodeCategory(c) != UnicodeCategory.Format;

    /// <summary>One value that is joined to an address, and where the address is in the text.</summary>
    /// <param name="IsEnclosed">A space does not part them: the value has to go from there.</param>
    public readonly record struct Joined(MessageSecrets.Occurrence Value, int From, int To, bool IsEnclosed);

    /// <summary>The place of an element among all of them, from its start to the end of what is in it.</summary>
    public sealed class Container(int start)
    {
        public int End { get; set; } = int.MaxValue;

        public bool Holds(int order) => start < order && order < End;
    }
}
