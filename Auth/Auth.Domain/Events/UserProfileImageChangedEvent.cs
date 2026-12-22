using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when an administrator set or removed the picture of somebody else's account.
/// </summary>
/// <param name="UserId">The account.</param>
/// <param name="Removed">Whether the picture was removed rather than set.</param>
/// <param name="ChangedBy">The administrator.</param>
public record UserProfileImageChangedEvent(
    Guid UserId,
    bool Removed,
    Guid ChangedBy) : IDomainEvent;
