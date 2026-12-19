using System.Text;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// A host's <c>Program.cs</c> as the source pins read it, with what is not code blanked to spaces at the same offsets
/// (review of #234). A pin then cannot pass on a comment that quotes the line it looks for, nor fail because a
/// comment sits between two lines it matches. One scanner, two views: comments blanked with strings kept, for the
/// pins that name a step or a message; comments and string contents blanked, for <c>StartupStepCoverageTests</c>,
/// which counts parentheses and finds calls.
/// </summary>
internal static class ProgramText
{
    /// <summary>The <c>Program.cs</c> of <paramref name="host"/>, comments blanked, strings kept.</summary>
    public static string WithoutComments(string host) =>
        BlankComments(File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), host, "Program.cs")));

    /// <summary>Blanks <c>//</c> and <c>/* */</c> comments; strings and character literals are kept.</summary>
    public static string BlankComments(string source) => Blank(source, strings: false);

    /// <summary>Blanks comments and the contents of string and character literals; their quotes are kept.</summary>
    public static string BlankCommentsAndStrings(string source) => Blank(source, strings: true);

    private static string Blank(string source, bool strings)
    {
        var code = new StringBuilder(source);
        var i = 0;
        while (i < source.Length)
        {
            if (source[i] == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                var end = source.IndexOf('\n', i);
                i = BlankUpTo(code, source, i, end < 0 ? source.Length : end);
            }
            else if (source[i] == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = BlankUpTo(code, source, i, end < 0 ? source.Length : end + 2);
            }
            else if (source[i] == '"' || source[i] == '\'')
            {
                var close = ClosingQuote(source, i);
                if (strings)
                {
                    BlankUpTo(code, source, i + 1, close);
                }

                i = close + 1;
            }
            else
            {
                i++;
            }
        }

        return code.ToString();
    }

    // Blanks source[start..end) except line breaks, so offsets and line numbers stay; returns end.
    private static int BlankUpTo(StringBuilder code, string source, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (source[i] != '\n' && source[i] != '\r')
            {
                code[i] = ' ';
            }
        }

        return end;
    }

    // The index of the quote that closes the literal opening at `open` (source.Length when none does). A verbatim
    // string (@"…", $@"…" or @$"…") doubles its quotes; any other literal escapes with a backslash.
    private static int ClosingQuote(string source, int open)
    {
        var quote = source[open];
        var verbatim = quote == '"'
            && ((open > 0 && source[open - 1] == '@') || (open > 1 && source[open - 2] == '@'));
        var i = open + 1;
        while (i < source.Length)
        {
            if (!verbatim && source[i] == '\\')
            {
                i += 2;
            }
            else if (source[i] == quote)
            {
                if (!verbatim || i + 1 >= source.Length || source[i + 1] != quote)
                {
                    return i;
                }

                i += 2;
            }
            else
            {
                i++;
            }
        }

        return source.Length;
    }
}
