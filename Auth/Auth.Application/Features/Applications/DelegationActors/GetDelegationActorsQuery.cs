using Auth.Application.DTOs;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using FluentValidation;
using MediatR;

namespace Auth.Application.Features.Applications.DelegationActors;

/// <summary>
/// The delegated-access list of one application (OI-293, OAuth token exchange): every actor
/// application other than itself, each with whether this application is open to it, plus every
/// application it is still open to that can no longer act, so that one can be closed.
/// </summary>
/// <param name="TargetApplicationId">The application whose list is read.</param>
public sealed record GetDelegationActorsQuery(Guid TargetApplicationId) : IRequest<ErrorOr<IReadOnlyList<DelegationActorDto>>>;

/// <summary>Validates <see cref="GetDelegationActorsQuery"/>.</summary>
public sealed class GetDelegationActorsQueryValidator : AbstractValidator<GetDelegationActorsQuery>
{
    public GetDelegationActorsQueryValidator()
    {
        RuleFor(x => x.TargetApplicationId).NotEmpty().WithErrorCode(ApplicationErrors.IdRequired.Code);
    }
}

/// <summary>Handles <see cref="GetDelegationActorsQuery"/>.</summary>
public sealed class GetDelegationActorsQueryHandler
    : IRequestHandler<GetDelegationActorsQuery, ErrorOr<IReadOnlyList<DelegationActorDto>>>
{
    private readonly IApplicationRepository _applications;
    private readonly IApplicationDelegationGrantRepository _grants;

    public GetDelegationActorsQueryHandler(
        IApplicationRepository applications,
        IApplicationDelegationGrantRepository grants)
    {
        _applications = applications;
        _grants = grants;
    }

    public async Task<ErrorOr<IReadOnlyList<DelegationActorDto>>> Handle(
        GetDelegationActorsQuery request,
        CancellationToken cancellationToken)
    {
        var target = await _applications.GetByIdAsync(request.TargetApplicationId, cancellationToken);
        if (target is null)
        {
            return ApplicationErrors.NotFound(request.TargetApplicationId);
        }

        var rows = await _grants.ListActorsAsync(target.Id, cancellationToken);

        return rows
            .Select(row => new DelegationActorDto
            {
                ApplicationId = row.ApplicationId,
                Code = row.Code,
                Name = row.Name,
                IsOpen = row.IsOpen,
                IsActor = row.IsActor,
                RequestsPerMinutePerPerson = row.RequestsPerMinutePerPerson,
            })
            .ToList();
    }
}
