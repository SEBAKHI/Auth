using System.Globalization;
using System.Text.RegularExpressions;

namespace Auth.Infrastructure.Notifications.Finishing;

/// <summary>
/// Finds an address that would be asked for over the network, the platform's own hosts included. The one
/// address that is not counted is a fixed file among the platform's stored images.
/// </summary>
/// <remarks>
/// A style is not parsed here: its escapes are decoded, and an address anywhere in it counts, in a comment, a
/// string or a selector too.
/// </remarks>
internal sealed partial class OutsideAddresses
{
    private readonly Regex? _storedImage;

    public OutsideAddresses(string? imageBaseUrl)
    {
        if (Uri.TryCreate(imageBaseUrl, UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
        {
            _storedImage = new Regex(
                Regex.Escape(imageBaseUrl!.TrimEnd('/') + "/") + @"(?![^\s""'()]*(?:\.\.|%))[\w\-./]+",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }

    [GeneratedRegex(@"//|\b(?:https?|ftp|wss?|file|blob|data):", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    [GeneratedRegex(@"\G(?:(?<data>data:)|[a-z]*:?/*(?:[^/?#\s@]*@)?(?<host>[^/?#\s""'(),;<>]*))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Host();

    /// <summary>Data that is an image or a font, up to where its url or its string ends.</summary>
    [GeneratedRegex(@"\bdata:(?:image/|font/|application/(?:x-)?font|application/vnd\.ms-fontobject)[^\s""'()]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImageOrFontData();

    /// <summary>An escape, or a real line break. An escaped line break is no break at all, and a real one ends the string or the url it is in.</summary>
    [GeneratedRegex(@"\\(?:(?<code>[0-9a-fA-F]{1,6})(?:\r\n|[ \t\r\n\f])?|(?<line>\r\n|[\n\r\f])|(?<self>.))|(?<break>[\r\n\f])", RegexOptions.Singleline)]
    private static partial Regex StyleEscape();

    private static readonly Regex StyleComment = new(
        @"(?<string>""(?:[^""\\\n]|\\.)*""|'(?:[^'\\\n]|\\.)*')|/\*.*?(?:\*/|\z)",
        RegexOptions.Singleline | RegexOptions.NonBacktracking);

    /// <summary>A piece of a style up to the ; { or } that ends it, where one in a string or in brackets does not.</summary>
    private static readonly Regex StylePiece = new(
        @"(?:""(?:[^""\\\n]|\\.)*""|'(?:[^'\\\n]|\\.)*'|\((?:""(?:[^""\\\n]|\\.)*""|'(?:[^'\\\n]|\\.)*'|\\.|[^()""'\\])*\)|\\.|[^;{}\\])*(?:[;{}]|\\?\z)",
        RegexOptions.Singleline | RegexOptions.NonBacktracking);

    /// <summary>A value as a browser reads an address: without control characters, and with every slash one way.</summary>
    public static string Plain(string value) =>
        string.Concat(value.Where(c => !char.IsControl(c))).Replace('\\', '/').Trim();

    /// <summary>The style as it is read: its escapes decoded, and a space between two comments that touch, whose marks are no address.</summary>
    public static string PlainStyle(string css) => Plain(StyleEscape().Replace(css, escape =>
        escape.Groups["code"].Success ? Character(escape.Groups["code"].Value)
        : escape.Groups["line"].Success ? string.Empty
        : escape.Groups["break"].Success ? " "
        : escape.Groups["self"].Value)).Replace("*//*", "*/ /*");

    /// <summary>The host of the outside address in a plain value: empty when it names none, null when there is no such address.</summary>
    public string? HostIn(string value, bool mayHoldImageData)
    {
        if (_storedImage?.Match(value) is { Success: true } stored && stored.Length == value.Length)
        {
            return null;
        }

        return FirstHost(mayHoldImageData ? ImageOrFontData().Replace(value, string.Empty) : value);
    }

    /// <inheritdoc cref="HostIn"/>
    public string? HostInStyle(string css)
    {
        var plain = ImageOrFontData().Replace(PlainStyle(css), string.Empty);
        return FirstHost(_storedImage?.Replace(plain, string.Empty) ?? plain);
    }

    /// <summary>
    /// The style without the declarations that hold an outside address, or that <paramref name="alsoRemove"/>
    /// picks from their plain text. The caller reads the result again: this is a cut, not a check.
    /// </summary>
    public string Clean(string css, Func<string, bool> alsoRemove)
    {
        var uncommented = StyleComment.Replace(css, piece => piece.Groups["string"].Success ? piece.Value : " ");
        return string.Concat(StylePiece.Matches(uncommented).Select(piece =>
            HostInStyle(piece.Value) is null && !alsoRemove(PlainStyle(piece.Value)) ? piece.Value
            // What it opened or closed stays balanced; the name matches no element.
            : piece.Value.EndsWith('{') ? "removed{"
            : piece.Value.EndsWith('}') ? "}"
            : string.Empty));
    }

    private static string? FirstHost(string value) =>
        Address().Match(value) is { Success: true } address
            ? Host().Match(value, address.Index).Groups["host"].Value
            : null;

    private static string Character(string code) =>
        int.Parse(code, NumberStyles.HexNumber, CultureInfo.InvariantCulture) is var point and > 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF)
            ? char.ConvertFromUtf32(point)
            : "\uFFFD";
}
