using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when an administrator brought an account that was not active back to active.
/// </summary>
public record UserActivatedEvent(
    Guid UserId,
    Guid ActivatedBy) : IDomainEvent;
