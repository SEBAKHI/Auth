using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace Auth.Infrastructure.Notifications.Finishing;

/// <summary>
/// Reads the markup of one message as a browser does, up to <see cref="MostCopies"/> elements that nobody wrote
/// and <see cref="MostNested"/> elements inside each other.
/// </summary>
/// <remarks>
/// A browser opens a formatting tag that was left open again in every paragraph that follows, so a short
/// message can ask for millions of elements. And for each tag the parser goes over the elements that are open.
/// With both limits, the time and the memory follow from the size of the message, which is limited already.
/// </remarks>
internal sealed class MarkupParser
{
    /// <summary>Far more than tags closed in the wrong order make in a message somebody wrote.</summary>
    public const int MostCopies = 1_000;

    /// <summary>
    /// Where browsers stop: they put what is deeper beside its parent. The parser does the same, and then a text
    /// can come before one that was written before it.
    /// </summary>
    public const int MostNested = 512;

    private static readonly IElementFactory<Document, HtmlElement> Elements =
        BrowsingContext.New(AngleSharp.Configuration.Default).GetService<IElementFactory<Document, HtmlElement>>()!;

    private readonly Counted _counted = new();
    private readonly IBrowsingContext _context;

    public MarkupParser() =>
        _context = BrowsingContext.New(AngleSharp.Configuration.Default.WithOnly<IElementFactory<Document, HtmlElement>>(_counted));

    /// <summary>Parses the part with one more tag after it, which is read as a tag only when all before it is closed.</summary>
    /// <returns>Null when a limit is reached, by this part or with those before it.</returns>
    public Markup? Parse(string part)
    {
        var last = false;
        var cuts = new MarkupCuts(part);
        var depths = new Dictionary<INode, int>(ReferenceEqualityComparer.Instance);
        INode? before = null;
        var options = new HtmlParserOptions
        {
            IsKeepingSourceReferences = true,
            MaximumDepth = MostNested,
            OnToken = cuts.Read,
            OnCreated = (element, position) =>
            {
                _counted.Copies--;
                last |= position.Index == part.Length;

                // An element gets its place after this, so the one before it is looked at.
                if (before is not null && DepthOf(before, depths) >= MostNested)
                {
                    throw new TooComplexException();
                }

                before = element;
            },
        };
        try
        {
            return new Markup(new HtmlParser(options, _context).ParseDocument(part + "<i>"), last, cuts.Found, cuts.Contents);
        }
        catch (TooComplexException)
        {
            return null;
        }
    }

    private static int DepthOf(INode element, Dictionary<INode, int> depths)
    {
        var above = new Stack<INode>();
        var depth = 0;
        for (var node = element; node is IElement && !depths.TryGetValue(node, out depth); node = node.Parent)
        {
            above.Push(node);
        }

        while (above.TryPop(out var node))
        {
            depths[node] = ++depth;
        }

        return depth;
    }

    /// <summary>One part of a message as the parser reads it. Every place is counted from the start of the part.</summary>
    /// <param name="Document">The elements and the texts in it.</param>
    /// <param name="IsClosed">Whether every tag, quote and comment in it is closed.</param>
    /// <param name="Unclear">What another program could cut in another place.</param>
    /// <param name="Contents">What stands in each style and noscript.</param>
    public sealed record Markup(
        INode Document, bool IsClosed, IReadOnlyList<MarkupCuts.Unclear> Unclear, IReadOnlyDictionary<int, (int From, int To)> Contents);

    /// <summary>
    /// The library's own elements. Every one the parser makes is asked for here, and it then says which ones a
    /// tag stands for: the rest are copies.
    /// </summary>
    private sealed class Counted : IElementFactory<Document, HtmlElement>
    {
        public int Copies { get; set; }

        public HtmlElement Create(Document document, string localName, string? prefix, NodeFlags flags) =>
            ++Copies > MostCopies ? throw new TooComplexException() : Elements.Create(document, localName, prefix, flags);
    }

    /// <summary>The parser has no other way to be stopped. It never leaves this class.</summary>
    private sealed class TooComplexException : Exception;
}
