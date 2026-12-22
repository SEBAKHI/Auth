using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when the details of an account were changed through the administrators' endpoint. A save
/// that changed nothing raises nothing, and neither does a person editing their own profile from
/// their profile page.
/// </summary>
/// <param name="UserId">The account.</param>
/// <param name="Changes">What changed; never empty.</param>
/// <param name="UpdatedBy">The administrator.</param>
public record UserProfileUpdatedEvent(
    Guid UserId,
    IReadOnlyList<ProfileFieldChange> Changes,
    Guid UpdatedBy) : IDomainEvent;
