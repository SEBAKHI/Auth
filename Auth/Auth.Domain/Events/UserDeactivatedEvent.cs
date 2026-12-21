using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when an administrator made an account inactive: it cannot sign in, and every way back
/// in has been revoked.
/// </summary>
public record UserDeactivatedEvent(
    Guid UserId,
    Guid DeactivatedBy) : IDomainEvent;
