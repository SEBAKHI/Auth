using System.Collections.Concurrent;
using Auth.Application.Features.Notifications.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Notifications.Finishing;

/// <summary>
/// OI-342: no message the product ships is refused or changed by the check: every version of every template, in
/// every language, inside the shipped layout, on both sides of each of its conditions.
/// </summary>
public class ShippedMessagesTests
{
    [Fact]
    public async Task EveryShippedMessage_IsSentAsItWasRendered_AndMayBePublishedAgain()
    {
        var (layout, strings) = SeededNotifications.Layout();
        var changed = new ConcurrentBag<string>();
        var states = 0;

        await Parallel.ForEachAsync(SeededNotifications.Translations(), async (t, cancellationToken) =>
        {
            var kit = new MessageKit(layout, strings, logos: true);
            foreach (var (name, values) in SeededNotifications.States(t.Ordinal, t.Subject + t.Body))
            {
                var message = $"template {t.Ordinal} version {t.Version} in {t.Language}, {name}";
                var checkedOnce = await kit.Service.RenderContentAsync(
                    new NotificationContentRenderRequest
                    {
                        LanguageCode = t.Language,
                        Subject = t.Subject,
                        BodyHtml = t.Body,
                        Variables = values,
                        // As the publish and rollback gates ask, with the type's own sample data.
                        FailOnUnknownVariables = name == "sample",
                    },
                    cancellationToken);
                if (checkedOnce.IsError)
                {
                    changed.Add($"{message}: refused, {checkedOnce.FirstError.Description}");
                    continue;
                }

                var sent = await kit.SendAsync(t.Body, subject: t.Subject, values: values, language: t.Language);
                if (sent.BodyHtml != checkedOnce.Value.BodyHtml || sent.BodyText != checkedOnce.Value.BodyText || sent.Subject != checkedOnce.Value.Subject)
                {
                    changed.Add($"{message}: sent differently");
                }

                Interlocked.Increment(ref states);
            }

            if (kit.Log.Entries.Count > 0)
            {
                changed.Add($"template {t.Ordinal} version {t.Version} in {t.Language}: {kit.Log.Entries[0].Message}");
            }
        });

        changed.Should().BeEmpty();
        states.Should().Be(1176, "252 translations, each with its sample data and every other state its conditions tell apart");
    }

    /// <summary>
    /// A name that looks like an address may stand right beside a code or a link, in a language that writes no
    /// space between them. That is the product's own text: nothing in it is reported or changed.
    /// </summary>
    [Fact]
    public async Task ShippedMessages_WithNamesThatLookLikeAddresses_AreSentWithoutAWordInTheLog()
    {
        var (layout, strings) = SeededNotifications.Layout();
        var found = new ConcurrentBag<string>();

        await Parallel.ForEachAsync(SeededNotifications.Translations(), async (t, _) =>
        {
            var kit = new MessageKit(layout, strings, logos: true, senderName: "Example.com");
            var values = new Dictionary<string, object?>(SeededNotifications.States(t.Ordinal, t.Subject + t.Body).First().Variables, StringComparer.Ordinal);
            foreach (var (name, value) in values.ToList())
            {
                if (value is string && name.EndsWith("Name", StringComparison.Ordinal))
                {
                    values[name] = "jane@example.com";
                }
            }

            await kit.SendAsync(t.Body, subject: t.Subject, values: values, language: t.Language);
            foreach (var line in kit.Log.Entries)
            {
                found.Add($"template {t.Ordinal} version {t.Version} in {t.Language}: {line.Message}");
            }
        });

        found.Should().BeEmpty();
    }

    [Fact]
    public async Task EveryShippedTemplate_PassesTheCheckOfPublishingAndRollingBack()
    {
        var (layout, strings) = SeededNotifications.Layout();
        var admin = Guid.NewGuid();
        var refused = new List<string>();
        var versions = SeededNotifications.Translations().GroupBy(t => (t.Ordinal, t.Version)).ToList();

        foreach (var version in versions)
        {
            var type = new NotificationType(
                Guid.NewGuid(), version.Key.Ordinal, version.Key.Ordinal, null, true, "[]", SeededNotifications.SampleDataOf(version.Key.Ordinal),
                true, DateTime.UtcNow, admin, null, null);
            var template = NotificationTemplate.Create(type.Id, null, NotificationChannelType.Email, "en", admin).Value;
            foreach (var t in version)
            {
                template.UpsertTranslation(t.Language, t.Subject, t.Body, null, admin).IsError.Should().BeFalse();
            }

            var result = await NotificationTemplateGate.CheckAsync(
                new MessageKit(layout, strings, logos: true).Service, template, type, template.DraftVersion!, CancellationToken.None);
            if (result.IsError)
            {
                refused.Add($"template {version.Key.Ordinal} version {version.Key.Version}: {result.FirstError.Description}");
            }
        }

        refused.Should().BeEmpty();
        versions.Should().HaveCount(SeededNotifications.TemplateVersionCount);
        versions.Should().OnlyContain(version => version.Count() == 7);
    }

    [Fact]
    public async Task TheShippedLayout_MayBePublishedAgain()
    {
        var (layout, strings) = SeededNotifications.Layout();

        (await new MessageKit().PublishLayoutAsync(layout, strings)).IsError.Should().BeFalse();
    }
}
