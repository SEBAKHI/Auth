using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when an organization was deleted, with its memberships and what they granted. The event
/// is what remains of its name.
/// </summary>
/// <param name="OrganizationId">The organization.</param>
/// <param name="Code">Its code.</param>
/// <param name="Name">Its name.</param>
/// <param name="OwnerId">Its owner at the time.</param>
/// <param name="DeletedBy">Who deleted it.</param>
public record OrganizationDeletedEvent(
    Guid OrganizationId,
    string Code,
    string Name,
    Guid OwnerId,
    Guid DeletedBy) : IDomainEvent;
