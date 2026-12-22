using System.Text.RegularExpressions;

namespace Auth.Infrastructure.Notifications.Finishing;

/// <summary>
/// Whether a value in a text stands by itself, or is joined without a space to what a mail program would turn
/// into an address, and so make part of a link.
/// </summary>
internal static partial class JoinedText
{
    [GeneratedRegex(@"//|@|[\p{L}\p{N}\-]\.[\p{L}\p{N}]", RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    [GeneratedRegex(@"(?:[\p{L}\p{N}\-]+\.)+[\p{L}\p{N}\-]+", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    /// <summary>Characters that take no room: they do not separate two words.</summary>
    [GeneratedRegex(@"\p{Cf}")]
    private static partial Regex Invisible();

    /// <summary>
    /// The values, in the order they stand in the text, that are joined to an address, each with the name of
    /// that address: empty when it has none.
    /// </summary>
    public static IEnumerable<(MessageSecrets.Occurrence Value, string Host)> In(string text, IEnumerable<MessageSecrets.Occurrence> values)
    {
        // Values joined to each other are one word, which is looked at once.
        var (end, host) = (0, (string?)null);
        foreach (var value in values)
        {
            if (value.From >= end)
            {
                (host, end) = WordAt(text, value.From, value.To);
            }

            if (host is not null)
            {
                yield return (value, host);
            }
        }
    }

    /// <summary>The name of the address in the word around a value, null when it is in none, and where the word ends.</summary>
    internal static (string? Host, int End) WordAt(string text, int from, int to)
    {
        var (start, end) = (from, to);
        while (start > 0 && !char.IsWhiteSpace(text[start - 1]))
        {
            start--;
        }

        while (end < text.Length && !char.IsWhiteSpace(text[end]))
        {
            end++;
        }

        if (start == from && end == to)
        {
            return (null, end);
        }

        var word = Invisible().Replace(text[start..end], string.Empty);
        return (Address().IsMatch(word) ? Name().Match(word).Value : null, end);
    }
}
