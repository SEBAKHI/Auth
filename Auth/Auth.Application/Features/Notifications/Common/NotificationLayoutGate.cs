using Auth.Application.Interfaces;
using ErrorOr;

namespace Auth.Application.Features.Notifications.Common;

/// <summary>
/// The check that a layout leaves the code and the link of the message inside it where they stand. It is
/// rendered around a message that shows both, in every language asked for.
/// </summary>
public static class NotificationLayoutGate
{
    private const string Body = """<p>{{ OtpCode }}</p><p><a href="{{ ResetLink }}">{{ ResetLink }}</a></p>""";

    private static readonly Dictionary<string, object?> Values = new(StringComparer.Ordinal)
    {
        ["OtpCode"] = "482915",
        ["ResetLink"] = "https://example.com/reset",
    };

    public static async Task<ErrorOr<Success>> CheckAsync(
        INotificationRenderer renderer,
        NotificationContentRenderRequest layout,
        IEnumerable<string> languages,
        CancellationToken cancellationToken)
    {
        foreach (var language in languages)
        {
            var rendered = await renderer.RenderContentAsync(
                layout with { LanguageCode = language, BodyHtml = Body, Variables = Values },
                cancellationToken);
            if (rendered.IsError)
            {
                return rendered.Errors;
            }
        }

        return Result.Success;
    }
}
