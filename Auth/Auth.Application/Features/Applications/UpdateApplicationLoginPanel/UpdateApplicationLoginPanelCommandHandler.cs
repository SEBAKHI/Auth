using Auth.Application.DTOs;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Applications.UpdateApplicationLoginPanel;

/// <summary>
/// Handles <see cref="UpdateApplicationLoginPanelCommand"/>. Saving what is already stored, or
/// naming neither value, writes nothing and raises no event. The answer is always what is stored.
/// </summary>
public sealed class UpdateApplicationLoginPanelCommandHandler
    : IRequestHandler<UpdateApplicationLoginPanelCommand, ErrorOr<ApplicationLoginPanelDto>>
{
    private readonly IApplicationRepository _applications;
    private readonly IPublisher _publisher;
    private readonly TimeProvider _time;
    private readonly ILogger<UpdateApplicationLoginPanelCommandHandler> _logger;

    public UpdateApplicationLoginPanelCommandHandler(
        IApplicationRepository applications,
        IPublisher publisher,
        TimeProvider time,
        ILogger<UpdateApplicationLoginPanelCommandHandler> logger)
    {
        _applications = applications;
        _publisher = publisher;
        _time = time;
        _logger = logger;
    }

    public async Task<ErrorOr<ApplicationLoginPanelDto>> Handle(
        UpdateApplicationLoginPanelCommand request,
        CancellationToken cancellationToken)
    {
        var application = await _applications.GetByIdAsync(request.ApplicationId, cancellationToken);
        if (application is null)
        {
            return ApplicationErrors.NotFound(request.ApplicationId);
        }

        var shownBefore = application.LoginPanelShown;
        var platformLogoShownBefore = application.LoginPlatformLogoShown;
        if (application.SetLoginPanel(request.Shown, request.PlatformLogoShown, request.ChangedBy))
        {
            if (!await _applications.UpdateLoginPanelAsync(application, cancellationToken))
            {
                // Deleted since it was read: nothing was written, and nothing is announced.
                return ApplicationErrors.NotFound(request.ApplicationId);
            }

            _logger.LogInformation(
                "Sign-in panel of application {ApplicationId} set to shown {Shown}, platform logo without it {PlatformLogoShown}, by {ChangedBy}",
                application.Id, application.LoginPanelShown, application.LoginPlatformLogoShown, request.ChangedBy);

            await _publisher.Publish(
                new ApplicationLoginPanelChangedEvent(
                    Guid.NewGuid(),
                    application.Id,
                    application.Code,
                    shownBefore,
                    application.LoginPanelShown,
                    platformLogoShownBefore,
                    application.LoginPlatformLogoShown,
                    request.ChangedBy,
                    _time.GetUtcNow()),
                CancellationToken.None);
        }

        return new ApplicationLoginPanelDto
        {
            LoginPanelShown = application.LoginPanelShown,
            LoginPlatformLogoShown = application.LoginPlatformLogoShown
        };
    }
}
