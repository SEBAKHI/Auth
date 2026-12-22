using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Entities;
using ErrorOr;

namespace Auth.Application.Features.Notifications.Common;

/// <summary>
/// The check a template version passes before it goes live, by publishing or by rolling back to it: every
/// translation is rendered with the type's sample data, so a syntax error, an unknown variable, or a code or
/// link of the message where it may not stand blocks all languages.
/// </summary>
public static class NotificationTemplateGate
{
    public static async Task<ErrorOr<Success>> CheckAsync(
        INotificationRenderer renderer,
        NotificationTemplate template,
        NotificationType type,
        NotificationTemplateVersion version,
        CancellationToken cancellationToken)
    {
        // The sample data is an administrator's text. A code or a link that is empty there would be shown
        // nowhere, and so be found nowhere: each one the type has gets a value, and which one does not matter.
        var sampleData = NotificationMapping.ParseSampleData(type.SampleDataJson)
            .ToDictionary(pair => pair.Key, pair => SecretVariables.IsSecret(pair.Key) ? pair.Key : pair.Value, StringComparer.Ordinal);
        foreach (var translation in version.Translations)
        {
            var rendered = await renderer.RenderContentAsync(
                new NotificationContentRenderRequest
                {
                    Channel = template.Channel,
                    ApplicationId = template.ApplicationId,
                    LanguageCode = translation.LanguageCode,
                    Subject = translation.Subject,
                    BodyHtml = translation.BodyHtml,
                    BodyText = translation.BodyText,
                    Variables = sampleData,
                    FailOnUnknownVariables = true
                },
                cancellationToken);
            if (rendered.IsError)
            {
                // Prefix the language so the editor can point at the failing tab.
                return Error.Validation(
                    code: rendered.FirstError.Code,
                    description: $"[{translation.LanguageCode}] {rendered.FirstError.Description}",
                    metadata: rendered.FirstError.Metadata is null ? null : new(rendered.FirstError.Metadata));
            }
        }

        return Result.Success;
    }
}
