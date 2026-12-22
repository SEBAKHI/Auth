using System.Text;

namespace Auth.Infrastructure.Notifications.Finishing;

/// <summary>One change to a text: what stands from <c>From</c> to <c>To</c> becomes <c>Text</c>.</summary>
/// <remarks>
/// The changes are made in the message as it was written, so everything else in it stays as it was, Outlook's
/// own markup included. They are cuts, not checks: the caller reads the result again with the parser.
/// </remarks>
internal readonly record struct Edit(int From, int To, string Text)
{
    public static string Apply(string text, IEnumerable<Edit> edits)
    {
        var result = new StringBuilder(text.Length);
        var from = 0;
        foreach (var edit in edits.Distinct().OrderBy(edit => edit.From).ThenByDescending(edit => edit.To))
        {
            // Inside what already went.
            if (edit.From < from)
            {
                continue;
            }

            result.Append(text, from, edit.From - from).Append(edit.Text);
            from = edit.To;
        }

        return result.Append(text, from, text.Length - from).ToString();
    }
}
