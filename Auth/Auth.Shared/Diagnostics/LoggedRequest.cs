using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Auth.Shared.Diagnostics;

/// <summary>
/// What a refusal line may say about the request it refused (OI-326): the route without its values,
/// and the sender's own words only as short tokens. Both hosts' limiter line and the browser request
/// barrier's line write through it.
/// </summary>
public static class LoggedRequest
{
    private const int LongestPath = 128;

    /// <summary>
    /// The matched endpoint's route template, so a value a route carries (an invitation's token)
    /// never reaches a line. A path is written only when there is no route template: no endpoint
    /// matched, or a method mismatch selected the framework's 405 endpoint, which has none. That path
    /// is cut at 128 characters, and its control, format, line- and paragraph-separator characters
    /// are replaced.
    /// </summary>
    public static string Route(HttpContext context)
    {
        if (context.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: { Length: > 0 } template })
        {
            return template;
        }

        return OneLine(context.Request.Path.Value ?? "/", LongestPath);
    }

    /// <summary><paramref name="text"/> without a character that ends or hides a line, cut at <paramref name="longest"/>.</summary>
    internal static string OneLine(string text, int longest)
    {
        if (text.Length <= longest && !text.Any(Unprintable))
        {
            return text;
        }

        var shown = new string(text.Take(longest).Select(c => Unprintable(c) ? '?' : c).ToArray());
        return text.Length > longest ? shown + "…" : shown;
    }

    /// <summary>
    /// A value the sender chose (a method, a header's value) as a short token of ASCII letters and
    /// dashes; <c>other</c> for anything else, <c>none</c> when absent.
    /// </summary>
    public static string Token(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "none";
        }

        var token = value.Trim();
        return token.Length is > 0 and <= 32 && token.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '-')
            ? token
            : "other";
    }

    private static bool Unprintable(char c) =>
        char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
