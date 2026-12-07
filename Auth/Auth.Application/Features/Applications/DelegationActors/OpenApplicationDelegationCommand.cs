using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Auth.Application.Features.Applications.DelegationActors;

/// <summary>
/// Opens an application to an actor application (OI-293, OAuth token exchange): the actor may then
/// act there for its own signed-in users, each with that person's own permissions. Every
/// application starts closed (owner decision Q2 (a)); opening an open pair changes nothing, its
/// rate limit included. A pair opens with the rate limit
/// <see cref="ApplicationDelegationGrant.DefaultRequestsPerMinutePerPerson"/> (OI-309, owner
/// decision D-309-1 (b)).
/// </summary>
/// <param name="TargetApplicationId">The application that opens itself.</param>
/// <param name="ActorApplicationId">The application allowed to act there.</param>
public sealed record OpenApplicationDelegationCommand(Guid TargetApplicationId, Guid ActorApplicationId)
    : IRequest<ErrorOr<Success>>
{
    /// <summary>The administrator opening it.</summary>
    public Guid OpenedBy { get; init; }
}

/// <summary>Validates <see cref="OpenApplicationDelegationCommand"/>.</summary>
public sealed class OpenApplicationDelegationCommandValidator : AbstractValidator<OpenApplicationDelegationCommand>
{
    public OpenApplicationDelegationCommandValidator()
    {
        RuleFor(x => x.TargetApplicationId).NotEmpty().WithErrorCode(ApplicationErrors.IdRequired.Code);
        RuleFor(x => x.ActorApplicationId).NotEmpty().WithErrorCode(ApplicationErrors.DelegationActorInvalid.Code);
    }
}

/// <summary>
/// Handles <see cref="OpenApplicationDelegationCommand"/>. The refusals, in order: the target is not
/// found; the actor is the target itself; the target demands a recent sign-in (owner decision Q6
/// (a)); the actor is not an actor application now (missing, inactive, deleted, or without an
/// active delegation key). An event is raised only when the pair was stored now.
/// </summary>
public sealed class OpenApplicationDelegationCommandHandler
    : IRequestHandler<OpenApplicationDelegationCommand, ErrorOr<Success>>
{
    private readonly IApplicationRepository _applications;
    private readonly IApplicationDelegationGrantRepository _grants;
    private readonly IPublisher _publisher;
    private readonly TimeProvider _time;
    private readonly ILogger<OpenApplicationDelegationCommandHandler> _logger;

    public OpenApplicationDelegationCommandHandler(
        IApplicationRepository applications,
        IApplicationDelegationGrantRepository grants,
        IPublisher publisher,
        TimeProvider time,
        ILogger<OpenApplicationDelegationCommandHandler> logger)
    {
        _applications = applications;
        _grants = grants;
        _publisher = publisher;
        _time = time;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(
        OpenApplicationDelegationCommand request,
        CancellationToken cancellationToken)
    {
        var target = await _applications.GetByIdAsync(request.TargetApplicationId, cancellationToken);
        if (target is null)
        {
            return ApplicationErrors.NotFound(request.TargetApplicationId);
        }

        var now = _time.GetUtcNow();
        var grant = ApplicationDelegationGrant.Create(target.Id, request.ActorApplicationId, request.OpenedBy, now.UtcDateTime);
        if (grant.IsError)
        {
            return grant.Errors;
        }

        var openable = target.EnsureCanBeOpenedToDelegation();
        if (openable.IsError)
        {
            return openable.Errors;
        }

        var actorCode = await _grants.FindActorCodeAsync(request.ActorApplicationId, cancellationToken);
        if (actorCode is null)
        {
            return ApplicationErrors.DelegationActorInvalid;
        }

        if (!await _grants.TryAddAsync(grant.Value, cancellationToken))
        {
            // Already open: nothing was written, so nothing is announced.
            return Result.Success;
        }

        _logger.LogInformation(
            "Application {TargetApplicationId} opened to delegated access by application {ActorApplicationId}, by {OpenedBy}",
            target.Id, request.ActorApplicationId, request.OpenedBy);

        // After the write, and not cancellable by the client: the pair is stored.
        await _publisher.Publish(
            new ApplicationDelegationOpenedEvent(
                Guid.NewGuid(), target.Id, target.Code, request.ActorApplicationId, actorCode,
                grant.Value.RequestsPerMinutePerPerson, request.OpenedBy, now),
            CancellationToken.None);

        return Result.Success;
    }
}
