using System.Data;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Notifications.Persistence;

public class NotificationPublishRepositoryTests
{
    private readonly Guid _actorId = Guid.NewGuid();

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task LayoutTryPublish_UsesRevisionCompareAndSwap(int affectedRows, bool expected)
    {
        var factory = new RecordingDbConnectionFactory(affectedRows);
        var repository = new NotificationLayoutRepository(factory);
        var layout = NotificationLayout.Create(
            null,
            NotificationChannelType.Email,
            "Default",
            "<html>{{ content | raw }}</html>",
            "{}",
            null,
            null,
            _actorId).Value;
        var revision = layout.ModifiedAt ?? layout.CreatedAt;
        layout.Publish(revision, _actorId).IsError.Should().BeFalse();

        var result = await repository.TryPublishAsync(layout, revision, CancellationToken.None);

        result.Should().Be(expected);
        factory.LastCommand.Should().NotBeNull();
        factory.LastCommand!.CommandText.Should().Contain("[ModifiedAt] = @ExpectedRevisionAt");
        factory.LastCommand.Parameters["Id"].Should().Be(layout.Id);
        factory.LastCommand.Parameters["ExpectedRevisionAt"].Should().Be(revision);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task TemplateTryPublish_UsesDraftAndRevisionCompareAndSwap(
        int affectedRows,
        bool expected)
    {
        var factory = new RecordingDbConnectionFactory(affectedRows);
        var repository = new NotificationTemplateRepository(factory);
        var template = CreateTemplate();
        var draftId = template.DraftVersionId!.Value;
        var revision = template.ModifiedAt ?? template.CreatedAt;
        template.Publish(draftId, revision, _actorId).IsError.Should().BeFalse();

        var result = await repository.TryPublishAsync(
            template,
            draftId,
            revision,
            CancellationToken.None);

        result.Should().Be(expected);
        factory.LastCommand.Should().NotBeNull();
        factory.LastCommand!.CommandText.Should().Contain("[DraftVersionId] = @ExpectedDraftVersionId");
        factory.LastCommand.CommandText.Should().Contain("[ModifiedAt] = @ExpectedRevisionAt");
        factory.LastCommand.Parameters["ExpectedDraftVersionId"].Should().Be(draftId);
        factory.LastCommand.Parameters["ExpectedRevisionAt"].Should().Be(revision);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task TemplateTryUnpublish_UsesPublishedVersionCompareAndSwap(
        int affectedRows,
        bool expected)
    {
        var factory = new RecordingDbConnectionFactory(affectedRows);
        var repository = new NotificationTemplateRepository(factory);
        var template = CreateTemplate();
        var draftId = template.DraftVersionId!.Value;
        var revision = template.ModifiedAt ?? template.CreatedAt;
        template.Publish(draftId, revision, _actorId).IsError.Should().BeFalse();
        var publishedId = template.PublishedVersionId!.Value;
        template.Unpublish(false, publishedId, _actorId).IsError.Should().BeFalse();

        var result = await repository.TryUnpublishAsync(
            template,
            publishedId,
            CancellationToken.None);

        result.Should().Be(expected);
        factory.LastCommand.Should().NotBeNull();
        factory.LastCommand!.CommandText.Should().Contain(
            "[PublishedVersionId] = @ExpectedPublishedVersionId");
        factory.LastCommand.Parameters["ExpectedPublishedVersionId"].Should().Be(publishedId);
    }

    /// <summary>
    /// The columns keep a date to 100 ns, and publishing compares it. A parameter of the default type is rounded
    /// to 3 ms: the draft that was just saved then looks like another one, and publishing it is refused.
    /// </summary>
    [Fact]
    public async Task LayoutDates_AreSentInFull()
    {
        var factory = new RecordingDbConnectionFactory(1);
        var repository = new NotificationLayoutRepository(factory);
        var layout = NotificationLayout.Create(
            null, NotificationChannelType.Email, "Default", "<html>{{ content | raw }}</html>", "{}", null, null, _actorId).Value;

        await repository.CreateAsync(layout, CancellationToken.None);
        var revision = layout.ModifiedAt ?? layout.CreatedAt;
        layout.Publish(revision, _actorId).IsError.Should().BeFalse();
        await repository.UpdateAsync(layout, CancellationToken.None);
        await repository.TryPublishAsync(layout, revision, CancellationToken.None);

        AssertDatesInFull(factory, "CreatedAt", "ModifiedAt", "PublishedAt", "ExpectedRevisionAt");
    }

    /// <inheritdoc cref="LayoutDates_AreSentInFull"/>
    [Fact]
    public async Task TemplateDates_AreSentInFull()
    {
        var factory = new RecordingDbConnectionFactory(1);
        var repository = new NotificationTemplateRepository(factory);
        var template = CreateTemplate();
        var draftId = template.DraftVersionId!.Value;

        await repository.CreateAsync(template, CancellationToken.None);
        await repository.UpdateAsync(template, CancellationToken.None);
        var revision = template.ModifiedAt ?? template.CreatedAt;
        template.Publish(draftId, revision, _actorId).IsError.Should().BeFalse();
        await repository.TryPublishAsync(template, draftId, revision, CancellationToken.None);
        template.Unpublish(false, draftId, _actorId).IsError.Should().BeFalse();
        await repository.TryUnpublishAsync(template, draftId, CancellationToken.None);

        AssertDatesInFull(factory, "CreatedAt", "ModifiedAt", "ExpectedRevisionAt");
    }

    /// <summary>A draft that is there already has its translations updated, not inserted.</summary>
    [Fact]
    public async Task DatesOfADraftThatIsThere_AreSentInFull()
    {
        var template = CreateTemplate();
        var factory = new RecordingDbConnectionFactory(1, rowFor: command =>
            command.CommandText.Contains("SELECT [Id]") ? new { Id = template.DraftVersionId!.Value }
            : command.CommandText.Contains("SELECT [LanguageCode]") ? new { LanguageCode = "en" }
            : null);
        template.UpsertTranslation("ar", "Subject", "<p>Hello</p>", null, _actorId).IsError.Should().BeFalse();

        await new NotificationTemplateRepository(factory).UpdateAsync(template, CancellationToken.None);

        factory.Commands.Should().Contain(command => command.CommandText.Contains("UPDATE [dbo].[NotificationTemplateTranslations]"));
        factory.Commands.Should().Contain(command => command.CommandText.Contains("INSERT INTO [dbo].[NotificationTemplateTranslations]"));
        AssertDatesInFull(factory, "ModifiedAt");
    }

    private static void AssertDatesInFull(RecordingDbConnectionFactory factory, params string[] names)
    {
        var dates = factory.Commands
            .SelectMany(command => command.ParameterTypes)
            .Where(parameter => parameter.Key.EndsWith("At", StringComparison.Ordinal))
            .ToList();

        dates.Select(date => date.Key).Distinct().Should().BeEquivalentTo(names);
        dates.Should().OnlyContain(date => date.Value == DbType.DateTime2);
    }

    private NotificationTemplate CreateTemplate()
    {
        var template = NotificationTemplate.Create(
            Guid.NewGuid(),
            null,
            NotificationChannelType.Email,
            "en",
            _actorId).Value;
        template.UpsertTranslation(
            "en",
            "Subject",
            "<p>Hello</p>",
            null,
            _actorId).IsError.Should().BeFalse();
        return template;
    }
}
