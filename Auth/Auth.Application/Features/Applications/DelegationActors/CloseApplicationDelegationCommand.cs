using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Auth.Application.Features.Applications.DelegationActors;

/// <summary>
/// Closes an application to an actor application (OI-293, OAuth token exchange): from then on the
/// actor obtains no new token for it. Never refused for an existing target, whatever became of the
/// actor (its key revoked, the application switched off or deleted), so a switch can always be
/// turned off; closing a closed pair changes nothing.
/// </summary>
/// <param name="TargetApplicationId">The application that closes itself.</param>
/// <param name="ActorApplicationId">The application that may no longer act there.</param>
public sealed record CloseApplicationDelegationCommand(Guid TargetApplicationId, Guid ActorApplicationId)
    : IRequest<ErrorOr<Success>>
{
    /// <summary>The administrator closing it.</summary>
    public Guid ClosedBy { get; init; }
}

/// <summary>
/// Validates <see cref="CloseApplicationDelegationCommand"/>: the target only, since closing is
/// never refused over its actor.
/// </summary>
public sealed class CloseApplicationDelegationCommandValidator : AbstractValidator<CloseApplicationDelegationCommand>
{
    public CloseApplicationDelegationCommandValidator()
    {
        RuleFor(x => x.TargetApplicationId).NotEmpty().WithErrorCode(ApplicationErrors.IdRequired.Code);
    }
}

/// <summary>
/// Handles <see cref="CloseApplicationDelegationCommand"/>. An event is raised only when an open
/// pair was removed now.
/// </summary>
public sealed class CloseApplicationDelegationCommandHandler
    : IRequestHandler<CloseApplicationDelegationCommand, ErrorOr<Success>>
{
    private readonly IApplicationRepository _applications;
    private readonly IApplicationDelegationGrantRepository _grants;
    private readonly IPublisher _publisher;
    private readonly TimeProvider _time;
    private readonly ILogger<CloseApplicationDelegationCommandHandler> _logger;

    public CloseApplicationDelegationCommandHandler(
        IApplicationRepository applications,
        IApplicationDelegationGrantRepository grants,
        IPublisher publisher,
        TimeProvider time,
        ILogger<CloseApplicationDelegationCommandHandler> logger)
    {
        _applications = applications;
        _grants = grants;
        _publisher = publisher;
        _time = time;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(
        CloseApplicationDelegationCommand request,
        CancellationToken cancellationToken)
    {
        var target = await _applications.GetByIdAsync(request.TargetApplicationId, cancellationToken);
        if (target is null)
        {
            return ApplicationErrors.NotFound(request.TargetApplicationId);
        }

        if (!await _grants.TryRemoveAsync(target.Id, request.ActorApplicationId, cancellationToken))
        {
            // Already closed: nothing was removed, so nothing is announced.
            return Result.Success;
        }

        _logger.LogInformation(
            "Application {TargetApplicationId} closed to delegated access by application {ActorApplicationId}, by {ClosedBy}",
            target.Id, request.ActorApplicationId, request.ClosedBy);

        // The pair is removed: the rest is not cancellable by the client. The actor's code is read
        // for the audit row only, deleted applications included; the event carries null when the
        // actor's row is gone.
        var actor = await _applications.GetByIdIncludingDeletedAsync(request.ActorApplicationId, CancellationToken.None);

        await _publisher.Publish(
            new ApplicationDelegationClosedEvent(
                Guid.NewGuid(), target.Id, target.Code, request.ActorApplicationId, actor?.Code, request.ClosedBy,
                _time.GetUtcNow()),
            CancellationToken.None);

        return Result.Success;
    }
}
