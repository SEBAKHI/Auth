using Auth.Application.Configuration;
using Auth.Application.Features.Notifications.Common;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Notifications.SendTestNotification;

/// <summary>
/// Handler for test sends: renders the chosen version's translation with sample
/// data and delivers it through the real channel strategy. Every message that left is
/// recorded: it carries the platform's name to an address the sender chose.
/// </summary>
/// <remarks>
/// To the administrator's own confirmed address it goes at once; to any other only after a recent
/// proof of who they are. The address is read from the account, never from the token, which keeps the
/// one it was issued with.
/// </remarks>
public class SendTestNotificationCommandHandler
    : IRequestHandler<SendTestNotificationCommand, ErrorOr<Success>>
{
    private readonly INotificationTemplateRepository _templateRepository;
    private readonly INotificationTypeRepository _typeRepository;
    private readonly INotificationRenderer _renderer;
    private readonly INotificationChannelFactory _channelFactory;
    private readonly IOptionsSnapshot<EmailSettings> _emailSettings;
    private readonly IUserRepository _userRepository;
    private readonly IReauthenticationGuard _reauthenticationGuard;
    private readonly IPublisher _publisher;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SendTestNotificationCommandHandler> _logger;

    public SendTestNotificationCommandHandler(
        INotificationTemplateRepository templateRepository,
        INotificationTypeRepository typeRepository,
        INotificationRenderer renderer,
        INotificationChannelFactory channelFactory,
        IOptionsSnapshot<EmailSettings> emailSettings,
        IUserRepository userRepository,
        IReauthenticationGuard reauthenticationGuard,
        IPublisher publisher,
        TimeProvider timeProvider,
        ILogger<SendTestNotificationCommandHandler> logger)
    {
        _templateRepository = templateRepository;
        _typeRepository = typeRepository;
        _renderer = renderer;
        _channelFactory = channelFactory;
        _emailSettings = emailSettings;
        _userRepository = userRepository;
        _reauthenticationGuard = reauthenticationGuard;
        _publisher = publisher;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(
        SendTestNotificationCommand request,
        CancellationToken cancellationToken)
    {
        if (!await IsOwnAddressAsync(request, cancellationToken))
        {
            var recent = await _reauthenticationGuard.EnsureRecentSignInAsync(
                request.RequestedBy, request.ActorSessionId, cancellationToken);
            if (recent.IsError)
            {
                return recent.Errors;
            }
        }

        var template = await _templateRepository.GetByIdAsync(request.TemplateId, cancellationToken);
        if (template is null)
        {
            return NotificationErrors.TemplateNotFound(request.TemplateId);
        }

        var type = await _typeRepository.GetByIdAsync(template.NotificationTypeId, cancellationToken);
        if (type is null)
        {
            return NotificationErrors.TypeNotFound(template.NotificationTypeId);
        }

        var version = request.VersionId is { } versionId
            ? template.Versions.FirstOrDefault(v => v.Id == versionId)
            : template.DraftVersion ?? template.PublishedVersion;
        if (version is null)
        {
            return request.VersionId is { } missing
                ? NotificationErrors.VersionNotFound(missing)
                : NotificationErrors.NotPublished;
        }

        var translation =
            version.Translations.FirstOrDefault(t =>
                string.Equals(t.LanguageCode, request.LanguageCode, StringComparison.OrdinalIgnoreCase))
            ?? version.Translations.FirstOrDefault(t =>
                string.Equals(t.LanguageCode, template.DefaultLanguage, StringComparison.OrdinalIgnoreCase));
        if (translation is null)
        {
            return NotificationErrors.TranslationNotFound(request.LanguageCode);
        }

        var rendered = await _renderer.RenderContentAsync(
            new NotificationContentRenderRequest
            {
                Channel = template.Channel,
                ApplicationId = template.ApplicationId,
                LanguageCode = translation.LanguageCode,
                Subject = translation.Subject,
                BodyHtml = translation.BodyHtml,
                BodyText = translation.BodyText,
                Variables = NotificationMapping.ParseSampleData(type.SampleDataJson)
            },
            cancellationToken);

        if (rendered.IsError)
        {
            return rendered.Errors;
        }

        var channel = _channelFactory.GetChannel(template.Channel);
        if (channel is null)
        {
            return NotificationErrors.ChannelNotSupported(template.Channel.ToString());
        }

        // From here on the caller may leave: a message that went out always leaves its audit row.
        var sendResult = await channel.SendAsync(
            rendered.Value with { RecipientAddress = request.RecipientEmail },
            CancellationToken.None);

        // While sending is switched off the channel answers success, but nothing leaves.
        if (!sendResult.IsError && _emailSettings.Value.Enabled)
        {
            await _publisher.Publish(
                new NotificationTestSentEvent(
                    Guid.NewGuid(), template.Id, template.ApplicationId, version.VersionNumber,
                    translation.LanguageCode, request.RecipientEmail, rendered.Value.Subject,
                    request.RequestedBy, _timeProvider.GetUtcNow()),
                CancellationToken.None);
        }

        if (!sendResult.IsError)
        {
            _logger.LogInformation(
                "Test notification sent: template {TemplateId} v{Version} [{Language}] to {Recipient} by {RequestedBy}",
                template.Id, version.VersionNumber, translation.LanguageCode,
                request.RecipientEmail, request.RequestedBy);
        }

        return sendResult;
    }

    /// <summary>Whether the message goes to the address the administrator's account has now, and has confirmed.</summary>
    private async Task<bool> IsOwnAddressAsync(SendTestNotificationCommand request, CancellationToken cancellationToken)
    {
        var sender = await _userRepository.GetByIdAsync(request.RequestedBy, cancellationToken);

        return sender is { EmailConfirmed: true }
            && string.Equals(sender.Email, request.RecipientEmail, StringComparison.OrdinalIgnoreCase);
    }
}
