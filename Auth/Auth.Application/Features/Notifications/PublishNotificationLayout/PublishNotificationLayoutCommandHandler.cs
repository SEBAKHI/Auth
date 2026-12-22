using Auth.Application.Common;
using Auth.Application.DTOs;
using Auth.Application.Features.Notifications.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Notifications.PublishNotificationLayout;

/// <summary>
/// Handler for publishing a layout. The draft is validated by rendering it with
/// probe content first — a broken layout breaks every email, so it can never go
/// live unchecked. Beyond syntax, the probe asserts the rendered output actually
/// contains the message body: a layout whose author removed the content slot
/// would otherwise publish successfully and blank every subsequent message. An email
/// layout must also write the card colour behind each logo it shows, or the logo's
/// built-in background would frame it in a box in every message. And in no language may
/// it put any of the message into an address on another site.
/// </summary>
public class PublishNotificationLayoutCommandHandler
    : IRequestHandler<PublishNotificationLayoutCommand, ErrorOr<NotificationLayoutDto>>
{
    // Alphanumeric-plus-hyphens on purpose: the marker survives HTML encoding,
    // so the check also passes for a layout using {{ content }} without | raw.
    private const string ContentProbeMarker = "NOTIFICATION-LAYOUT-CONTENT-PROBE-93C2";
    private readonly INotificationLayoutRepository _layoutRepository;
    private readonly IApplicationRepository _applicationRepository;
    private readonly INotificationRenderer _renderer;
    private readonly ITemplateCacheInvalidator _cacheInvalidator;
    private readonly EmailLogoRenditions _emailLogoRenditions;
    private readonly IPublisher _publisher;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PublishNotificationLayoutCommandHandler> _logger;

    public PublishNotificationLayoutCommandHandler(
        INotificationLayoutRepository layoutRepository,
        IApplicationRepository applicationRepository,
        INotificationRenderer renderer,
        ITemplateCacheInvalidator cacheInvalidator,
        EmailLogoRenditions emailLogoRenditions,
        IPublisher publisher,
        TimeProvider timeProvider,
        ILogger<PublishNotificationLayoutCommandHandler> logger)
    {
        _layoutRepository = layoutRepository;
        _applicationRepository = applicationRepository;
        _renderer = renderer;
        _cacheInvalidator = cacheInvalidator;
        _emailLogoRenditions = emailLogoRenditions;
        _publisher = publisher;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<ErrorOr<NotificationLayoutDto>> Handle(
        PublishNotificationLayoutCommand request,
        CancellationToken cancellationToken)
    {
        var layout = await _layoutRepository.GetByIdAsync(request.LayoutId, cancellationToken);
        if (layout is null)
        {
            return NotificationErrors.LayoutNotFound(request.LayoutId);
        }

        var targetResult = layout.ValidatePublishTarget(request.ExpectedRevisionAt);
        if (targetResult.IsError)
        {
            return targetResult.Errors;
        }

        // Publish gate: the draft must compose cleanly with probe content...
        var draft = new NotificationContentRenderRequest
        {
            Channel = layout.Channel,
            ApplicationId = layout.ApplicationId,
            LanguageCode = "en",
            Subject = "Preview",
            BodyHtml = $"<p>{ContentProbeMarker}</p>",
            LayoutContentOverride = layout.DraftContent,
            LayoutStringsJsonOverride = layout.DraftStringsJson,
            LayoutCardColorsOverride = layout.DraftCardColors
        };
        var probe = await _renderer.RenderContentAsync(draft, cancellationToken);
        if (probe.IsError)
        {
            return probe.Errors;
        }

        // ...and the probe body must actually appear in the output — otherwise
        // the content slot is missing and every message would arrive empty.
        if (!probe.Value.BodyHtml.Contains(ContentProbeMarker, StringComparison.Ordinal))
        {
            return NotificationErrors.LayoutContentSlotMissing;
        }

        // Every language, not only this one: a layout's strings and conditions differ between them.
        var gate = await NotificationLayoutGate.CheckAsync(_renderer, draft, Languages.Supported, cancellationToken);
        if (gate.IsError)
        {
            return gate.Errors;
        }

        if (layout.Channel == NotificationChannelType.Email)
        {
            var backgrounds = layout.CheckLogoBackgrounds(probe.Value.BodyHtml);
            if (backgrounds.IsError)
            {
                return backgrounds.Errors;
            }

            // Before going live, so the first message sent on the new colours finds them.
            await _emailLogoRenditions.EnsureAsync(layout.DraftCardColors, cancellationToken);
        }

        var result = layout.Publish(request.ExpectedRevisionAt, request.PublishedBy);
        if (result.IsError)
        {
            return result.Errors;
        }

        var persisted = await _layoutRepository.TryPublishAsync(
            layout,
            request.ExpectedRevisionAt,
            cancellationToken);
        if (!persisted)
        {
            return NotificationErrors.LayoutPublishTargetChanged;
        }
        _cacheInvalidator.InvalidateLayout(layout.Channel, layout.ApplicationId);

        // The layout is live: a caller who left must not leave it without its audit row.
        await _publisher.Publish(
            new NotificationLayoutPublishedEvent(
                Guid.NewGuid(), layout.Id, layout.ApplicationId, layout.Channel, layout.Name,
                request.PublishedBy, _timeProvider.GetUtcNow()),
            CancellationToken.None);

        _logger.LogInformation(
            "Notification layout published: {LayoutId} (application {ApplicationId}) by {PublishedBy}",
            layout.Id, layout.ApplicationId, request.PublishedBy);

        string? applicationName = null;
        if (layout.ApplicationId is { } applicationId)
        {
            var application = await _applicationRepository.GetByIdAsync(applicationId, cancellationToken);
            applicationName = application?.Name;
        }

        return NotificationMapping.ToLayoutDto(layout, applicationName);
    }
}
