using System.Text.Encodings.Web;
using Auth.Application.Interfaces;

namespace Auth.Infrastructure.Notifications.Finishing;

/// <summary>A message with its values in place, safe to send, and what had to be taken out of it to make it so.</summary>
/// <param name="Violations">Empty when the message is exactly what the templates made.</param>
/// <param name="IsOnlyInHtml">None of the violations is in the subject or in the plain text, which have no layout.</param>
internal sealed record FinishedMessage(string Subject, string BodyHtml, string BodyText, IReadOnlyList<Violation> Violations, bool IsOnlyInHtml);

/// <summary>
/// The last step of every message: puts the codes and the links in, after the message is checked. A message
/// with nothing wrong in it leaves character by character as the templates made it. From any other, what is
/// wrong is taken out, and the code or the link still arrives: signing in never breaks because of a design.
/// </summary>
internal sealed class MessageFinisher(MessageSecrets secrets, OutsideAddresses addresses, WrittenText written)
{
    /// <param name="subject">The rendered subject.</param>
    /// <param name="html">The rendered message in its layout: empty for a channel that has none.</param>
    /// <param name="text">The rendered plain text.</param>
    /// <param name="isTextDerived">
    /// The text was made from the HTML, which can bring together what stood apart there. That is nothing an
    /// administrator wrote or could correct, so a space is put back and nothing is said.
    /// </param>
    /// <param name="changedVariables">
    /// What the template does not print as it was given. A code or a link among these comes out as random
    /// letters, which nobody can type or follow, so the message gets it once more.
    /// </param>
    public FinishedMessage Finish(string subject, string html, string text, bool isTextDerived, IReadOnlyList<ChangedVariable> changedVariables)
    {
        var changed = secrets.All.Where(secret => changedVariables.Any(variable => variable.Name == secret.Name)).ToList();
        var violations = changedVariables
            .Where(variable => changed.Any(secret => secret.Name == variable.Name))
            .Select(variable => new Violation(variable.Expression, string.Empty))
            .ToList();
        var inTemplate = violations.Count;
        html = FinishHtml(html, changed, violations, out var isCompleted);
        var inHtml = violations.Count;
        subject = Separate(subject, violations);
        text = Separate(text, isTextDerived ? [] : violations);

        // The text is one more way to read the same message: it is completed when the HTML is, or stands for it.
        var missing = secrets.AreIn(text) ? changed : secrets.All;
        if ((isCompleted || html.Length == 0) && missing.Count > 0)
        {
            if (violations.Count == 0)
            {
                violations.Add(new Violation(HtmlReading.NameOf(missing[0]), string.Empty));
            }

            text = string.Join('\n', [text, .. missing.Select(secret => secret.Marker)]);
        }

        return new FinishedMessage(
            secrets.Fill(subject, value => value),
            secrets.Fill(html, HtmlEncoder.Default.Encode),
            secrets.Fill(text, value => value),
            violations,
            inTemplate == 0 && inHtml == violations.Count);
    }

    /// <summary>Whether a template's own part of the message is right by itself, before the layout goes around it.</summary>
    public bool IsSafe(string html) => Read(html).Violations.Count == 0;

    private HtmlReading Read(string html) => new(secrets.Number(html), secrets, addresses, written);

    /// <summary>The message as it was when nothing is wrong, mended when that helps, and empty when it does not.</summary>
    /// <param name="html">The rendered message.</param>
    /// <param name="changed">The values to add at the end although some are shown.</param>
    /// <param name="violations">Gets what is found.</param>
    /// <param name="isCompleted">Whether a value was added at the end.</param>
    private string FinishHtml(string html, IReadOnlyList<MessageSecrets.Secret> changed, List<Violation> violations, out bool isCompleted)
    {
        isCompleted = false;
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        var reading = Read(html.Replace("\r\n", "\n").Replace('\r', '\n'));
        if (reading.Violations.Count == 0 && changed.Count == 0)
        {
            return html;
        }

        violations.AddRange(reading.Violations);
        html = reading.Mend();
        reading = Read(html);
        var missing = reading.MissesTheValues ? secrets.All : changed;
        if (missing.Count > 0)
        {
            html = With(missing, html);
            reading = Read(html);
            isCompleted = true;
        }

        return reading.Violations.Count == 0 ? html : string.Empty;
    }

    private static string With(IReadOnlyList<MessageSecrets.Secret> values, string html)
    {
        var lines = string.Concat(values.Select(secret => secret.IsLink
            ? $"<p><a href=\"{secret.Marker}\">{secret.Marker}</a></p>"
            : $"<p>{secret.Marker}</p>"));
        var end = html.LastIndexOf("</body", StringComparison.OrdinalIgnoreCase);
        return html.Insert(end < 0 ? html.Length : end, lines);
    }

    /// <summary>Puts a space between a value and an address it is joined to.</summary>
    private string Separate(string text, List<Violation> violations)
    {
        var numbered = secrets.Number(text);
        var joined = JoinedText.In(numbered, secrets.Find(numbered)).ToList();
        if (joined.Count == 0)
        {
            return text;
        }

        violations.AddRange(joined.Select(found => new Violation(HtmlReading.NameOf(found.Value.Secret), written.Host(found.Host))));
        return secrets.WithoutNumbers(Edit.Apply(
            numbered,
            joined.SelectMany(found => new Edit[] { new(found.Value.From, found.Value.From, " "), new(found.Value.To, found.Value.To, " ") })));
    }
}
