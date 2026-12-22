using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Organizations.DeleteOrganization;

/// <summary>
/// Handler for deleting an organization.
/// Only the organization owner can delete it.
/// </summary>
public class DeleteOrganizationCommandHandler : IRequestHandler<DeleteOrganizationCommand, ErrorOr<Deleted>>
{
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IPublisher _publisher;
    private readonly ILogger<DeleteOrganizationCommandHandler> _logger;

    public DeleteOrganizationCommandHandler(
        IOrganizationRepository organizationRepository,
        IPublisher publisher,
        ILogger<DeleteOrganizationCommandHandler> logger)
    {
        _organizationRepository = organizationRepository;
        _publisher = publisher;
        _logger = logger;
    }

    public async Task<ErrorOr<Deleted>> Handle(
        DeleteOrganizationCommand request,
        CancellationToken cancellationToken)
    {
        var organization = await _organizationRepository.GetByIdAsync(request.OrganizationId, cancellationToken);
        if (organization == null)
        {
            return OrganizationErrors.NotFound(request.OrganizationId);
        }

        // Only the owner can delete — unless the caller administers all organizations.
        if (!request.PlatformScope && organization.OwnerId != request.RequestedBy)
        {
            return OrganizationErrors.NotOwner;
        }

        // Delete organization (cascades to members, apps, etc. via FK constraints)
        await _organizationRepository.DeleteAsync(request.OrganizationId, cancellationToken);

        // The memberships went with it, so this event is what remains of who was there to manage.
        await _publisher.Publish(
            new OrganizationDeletedEvent(
                organization.Id, organization.Code, organization.Name, organization.OwnerId, request.RequestedBy),
            CancellationToken.None);

        _logger.LogInformation(
            "Organization deleted: {OrganizationId} ({OrganizationCode}) by {RequestedBy}",
            organization.Id, organization.Code, request.RequestedBy);

        return Result.Deleted;
    }
}
