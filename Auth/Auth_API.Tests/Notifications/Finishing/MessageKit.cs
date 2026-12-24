using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Features.Notifications.PublishNotificationLayout;
using Auth.Application.Features.Notifications.PublishNotificationTemplate;
using Auth.Application.Features.Notifications.RollbackNotificationTemplate;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Notifications;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Notifications;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Notifications.Finishing;

/// <summary>
/// The real rendering service and the real publish handlers over one template and one layout, with only the
/// database behind them made up.
/// </summary>
internal sealed class MessageKit
{
    public const string PlainLayout = "<html><body>{{ content | raw }}</body></html>";
    public const string Images = "https://auth.example.com/uploads/images";
    public const string Code = "482915";
    public const string ResetLink = "https://accounts.example.com/reset#token=Vq3xK9dLw2";

    private static readonly Guid Admin = Guid.NewGuid();

    private readonly Mock<INotificationTemplateRepository> _templates = new();
    private readonly Mock<INotificationLayoutRepository> _layouts = new();
    private readonly Mock<INotificationTypeRepository> _types = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IPlatformSettingsRepository> _platform = new();

    public CapturingLogger<NotificationRenderingService> Log { get; } = new();
    public Mock<IPublisher> Publisher { get; } = new();
    public Guid LayoutId { get; } = Guid.NewGuid();
    public Guid TemplateId { get; } = Guid.NewGuid();
    public NotificationRenderingService Service { get; }

    /// <summary>The code in the type's sample data, as JSON: an administrator can write anything there.</summary>
    public string SampleCode { get; init; } = $"\"{Code}\"";

    public MessageKit(string layout = PlainLayout, string layoutStrings = "{}", string imageBaseUrl = Images, bool logos = false, string senderName = "Example Platform")
    {
        var urls = new Mock<IImageUrlComposer>();
        var images = new Mock<IImageStorageService>();
        if (logos)
        {
            urls.Setup(u => u.Compose(It.IsAny<string?>())).Returns((string? key) => key is null ? null : $"https://images.example.com/{key}");
            images.Setup(s => s.GetEmailLogoRenditionAsync(It.IsAny<string?>(), It.IsAny<EmailLogoVariant>(), It.IsAny<CardColor>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string? _, EmailLogoVariant variant, CardColor _, CancellationToken _) => new EmailLogoRendition($"logo-{variant}.png", 180, 40));
        }

        _layouts.Setup(r => r.GetPublishedAsync(NotificationChannelType.Email, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotificationLayoutRenderSource(LayoutId, null, layout, layoutStrings, CardColors.Default));
        _layouts.Setup(r => r.TryPublishAsync(It.IsAny<NotificationLayout>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _templates.Setup(r => r.TryPublishAsync(It.IsAny<NotificationTemplate>(), It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        Service = new NotificationRenderingService(
            new TemplateCache(new MemoryCache(new MemoryCacheOptions())),
            _templates.Object,
            _layouts.Object,
            new Mock<IUserRepository>().Object,
            _applications.Object,
            _platform.Object,
            new FluidTemplateRenderer(TimeProvider.System),
            urls.Object,
            images.Object,
            TestHelpers.CreateOptions(new EmailSettings { SenderName = senderName, FrontendBaseUrl = "https://app.example.com" }),
            TestHelpers.CreateOptions(new ImageStorageSettings { PublicBaseUrl = imageBaseUrl }),
            Log);
    }

    public static Dictionary<string, object?> Values(string code = Code, string link = ResetLink) => new(StringComparer.Ordinal)
    {
        ["UserName"] = "Jane",
        ["OtpCode"] = code,
        ["ResetLink"] = link,
        ["SignInLink"] = "https://accounts.example.com/login",
        ["ExpirationMinutes"] = "15",
    };

    /// <summary>Sends a message whose template is already published, past every check of today.</summary>
    public async Task<RenderedNotification> SendAsync(
        string body, string? text = null, string subject = "Hello", Dictionary<string, object?>? values = null, string language = "en")
    {
        _templates.Setup(r => r.GetPublishedAsync("sign-in", NotificationChannelType.Email, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotificationTemplateRenderSource(TemplateId, Guid.NewGuid(), 7, null, language, [new(language, subject, body, text)]));
        var sent = await Service.RenderAsync(
            new NotificationRequest { TypeCode = "sign-in", RecipientAddress = "jane@example.com", LanguageCode = language, Variables = values ?? Values() },
            CancellationToken.None);
        sent.IsError.Should().BeFalse(sent.IsError ? sent.FirstError.Description : "a message is never held back");
        return sent.Value;
    }

    public async Task<ErrorOr<Success>> PublishAsync(string body, string? text = null, string subject = "Hello")
    {
        var template = Template(body, text, subject);
        var result = await new PublishNotificationTemplateCommandHandler(
                _templates.Object, _types.Object, _applications.Object, Service,
                new Mock<ITemplateCacheInvalidator>().Object, new Mock<IDomainEventDispatcher>().Object,
                new Mock<ILogger<PublishNotificationTemplateCommandHandler>>().Object)
            .Handle(
                new PublishNotificationTemplateCommand(template.Id, template.DraftVersionId!.Value, template.ModifiedAt ?? template.CreatedAt) { PublishedBy = Admin },
                CancellationToken.None);
        _templates.Verify(
            r => r.TryPublishAsync(template, It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Exactly(result.IsError ? 0 : 1));
        return result.IsError ? result.Errors : Result.Success;
    }

    /// <summary>Goes back to a version that was published before the check existed.</summary>
    public async Task<ErrorOr<Success>> RollbackAsync(string body, string? text = null, string subject = "Hello")
    {
        var template = Template(body, text, subject);
        PublishDraft(template);
        var old = template.PublishedVersionId!.Value;
        template.UpsertTranslation("en", "Hello", "<p>{{ OtpCode }}</p>", null, Admin);
        PublishDraft(template);
        template.ClearDomainEvents();

        var result = await new RollbackNotificationTemplateCommandHandler(
                _templates.Object, _types.Object, _applications.Object, Service,
                new Mock<ITemplateCacheInvalidator>().Object, new Mock<IDomainEventDispatcher>().Object,
                new Mock<ILogger<RollbackNotificationTemplateCommandHandler>>().Object)
            .Handle(new RollbackNotificationTemplateCommand(template.Id, old) { RolledBackBy = Admin }, CancellationToken.None);
        _templates.Verify(r => r.UpdateAsync(template, It.IsAny<CancellationToken>()), Times.Exactly(result.IsError ? 0 : 1));
        return result.IsError ? result.Errors : Result.Success;
    }

    public async Task<ErrorOr<Success>> PublishLayoutAsync(string content, string strings = "{}", CancellationToken cancellationToken = default)
    {
        var layout = NotificationLayout.Create(null, NotificationChannelType.Email, "Default", content, strings, null, null, Admin).Value;
        _layouts.Setup(r => r.GetByIdAsync(layout.Id, It.IsAny<CancellationToken>())).ReturnsAsync(layout);
        var result = await new PublishNotificationLayoutCommandHandler(
                _layouts.Object, _applications.Object, Service, new Mock<ITemplateCacheInvalidator>().Object,
                new EmailLogoRenditions(_platform.Object, _layouts.Object, new Mock<IImageStorageService>().Object, new Mock<ILogger<EmailLogoRenditions>>().Object),
                Publisher.Object, TimeProvider.System,
                new Mock<ILogger<PublishNotificationLayoutCommandHandler>>().Object)
            .Handle(new PublishNotificationLayoutCommand(layout.Id, layout.ModifiedAt ?? layout.CreatedAt) { PublishedBy = Admin }, cancellationToken);
        _layouts.Verify(
            r => r.TryPublishAsync(layout, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Exactly(result.IsError ? 0 : 1));
        return result.IsError ? result.Errors : Result.Success;
    }

    public static Guid Administrator => Admin;

    private NotificationTemplate Template(string body, string? text, string subject)
    {
        var typeId = Guid.NewGuid();
        var template = NotificationTemplate.Create(typeId, null, NotificationChannelType.Email, "en", Admin).Value;
        template.UpsertTranslation("en", subject, body, text, Admin);
        _templates.Setup(r => r.GetByIdAsync(template.Id, It.IsAny<CancellationToken>())).ReturnsAsync(template);
        _types.Setup(r => r.GetByIdAsync(typeId, It.IsAny<CancellationToken>())).ReturnsAsync(new NotificationType(
            typeId, "sign-in", "Sign-in", null, true, "[]",
            $$"""{"UserName":"Jane","OtpCode":{{SampleCode}},"ResetLink":"{{ResetLink}}","SignInLink":"https://accounts.example.com/login","ExpirationMinutes":"15"}""",
            true, DateTime.UtcNow, Admin, null, null));
        return template;
    }

    private static void PublishDraft(NotificationTemplate template) =>
        template.Publish(template.DraftVersionId!.Value, template.ModifiedAt ?? template.CreatedAt, Admin).IsError.Should().BeFalse();
}
