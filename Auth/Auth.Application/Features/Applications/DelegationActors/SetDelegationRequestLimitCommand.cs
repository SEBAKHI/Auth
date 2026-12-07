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
/// Sets the rate limit of an open delegation pair (OI-309): how many requests the actor's server
/// may send the target for one person in one minute, or no limit. IAM writes it into every token it
/// exchanges for the pair from then on; the actor's server counts and refuses the extra requests.
/// Never opens a pair: a pair that is not open is refused, so a limit saved from a stale page cannot
/// re-open a pair another administrator has just closed.
/// </summary>
/// <param name="TargetApplicationId">The application whose limit is set.</param>
/// <param name="ActorApplicationId">The application the limit applies to.</param>
/// <param name="RequestsPerMinutePerPerson">The limit; null removes it.</param>
public sealed record SetDelegationRequestLimitCommand(
    Guid TargetApplicationId,
    Guid ActorApplicationId,
    int? RequestsPerMinutePerPerson) : IRequest<ErrorOr<Success>>
{
    /// <summary>The administrator setting it.</summary>
    public Guid ChangedBy { get; init; }

    /// <summary>
    /// Whether the request stated a limit at all, <c>null</c> included. A body that names no limit
    /// is refused, never read as "no limit"; a command built in code states the limit it carries.
    /// </summary>
    public bool IsLimitStated { get; init; } = true;
}

/// <summary>
/// Validates <see cref="SetDelegationRequestLimitCommand"/>: the target, and that the request stated
/// a limit. The limit's range is the pair's own rule
/// (<see cref="ApplicationDelegationGrant.CheckRequestsPerMinutePerPerson"/>), and an actor that is
/// not open here is answered by the write.
/// </summary>
public sealed class SetDelegationRequestLimitCommandValidator : AbstractValidator<SetDelegationRequestLimitCommand>
{
    public SetDelegationRequestLimitCommandValidator()
    {
        RuleFor(x => x.TargetApplicationId).NotEmpty().WithErrorCode(ApplicationErrors.IdRequired.Code);
        RuleFor(x => x.IsLimitStated).Equal(true)
            .WithErrorCode(ApplicationErrors.DelegationRequestLimitInvalid.Code)
            .OverridePropertyName(nameof(SetDelegationRequestLimitCommand.RequestsPerMinutePerPerson));
    }
}

/// <summary>
/// Handles <see cref="SetDelegationRequestLimitCommand"/>. The refusals, in order: the target is not
/// found (404); the limit is out of range (400 <c>Application.DelegationRequestLimitInvalid</c>);
/// the pair is not open (409 <c>Application.DelegationNotOpen</c>). An event is raised only when
/// the stored value changed now.
/// </summary>
public sealed class SetDelegationRequestLimitCommandHandler
    : IRequestHandler<SetDelegationRequestLimitCommand, ErrorOr<Success>>
{
    private readonly IApplicationRepository _applications;
    private readonly IApplicationDelegationGrantRepository _grants;
    private readonly IPublisher _publisher;
    private readonly TimeProvider _time;
    private readonly ILogger<SetDelegationRequestLimitCommandHandler> _logger;

    public SetDelegationRequestLimitCommandHandler(
        IApplicationRepository applications,
        IApplicationDelegationGrantRepository grants,
        IPublisher publisher,
        TimeProvider time,
        ILogger<SetDelegationRequestLimitCommandHandler> logger)
    {
        _applications = applications;
        _grants = grants;
        _publisher = publisher;
        _time = time;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(
        SetDelegationRequestLimitCommand request,
        CancellationToken cancellationToken)
    {
        var target = await _applications.GetByIdAsync(request.TargetApplicationId, cancellationToken);
        if (target is null)
        {
            return ApplicationErrors.NotFound(request.TargetApplicationId);
        }

        var limit = ApplicationDelegationGrant.CheckRequestsPerMinutePerPerson(request.RequestsPerMinutePerPerson);
        if (limit.IsError)
        {
            return limit.Errors;
        }

        // The actor's code is for the audit row only, deleted applications included (null when its
        // row is gone). Read before the write, so a failed read stores nothing: once the limit is
        // stored, the event is never skipped (a retry of the same value would announce nothing).
        var actor = await _applications.GetByIdIncludingDeletedAsync(request.ActorApplicationId, cancellationToken);

        var change = await _grants.TrySetRequestLimitAsync(
            target.Id, request.ActorApplicationId, limit.Value, cancellationToken);
        if (change is null)
        {
            var opened = ApplicationDelegationGrant.Create(
                target.Id, request.ActorApplicationId, request.ChangedBy, _time.GetUtcNow().UtcDateTime);
            if (opened.IsError)
            {
                return opened.Errors;
            }

            await _grants.TryAddAsync(opened.Value, cancellationToken);
            change = await _grants.TrySetRequestLimitAsync(
                target.Id, request.ActorApplicationId, limit.Value, cancellationToken);
            if (change is null)
            {
                return ApplicationErrors.DelegationNotOpen;
            }
        }

        if (!change.Changed)
        {
            // The same value as stored: nothing changed, so nothing is announced.
            return Result.Success;
        }

        _logger.LogInformation(
            "Rate limit of application {TargetApplicationId} for application {ActorApplicationId} changed from {Before} to {After} requests per minute per person, by {ChangedBy}",
            target.Id, request.ActorApplicationId, change.Before, change.After, request.ChangedBy);

        // The limit is stored: the announcement is not cancellable by the client.
        await _publisher.Publish(
            new ApplicationDelegationRequestLimitChangedEvent(
                Guid.NewGuid(), target.Id, target.Code, request.ActorApplicationId, actor?.Code,
                change.Before, change.After, request.ChangedBy, _time.GetUtcNow()),
            CancellationToken.None);

        return Result.Success;
    }
}
