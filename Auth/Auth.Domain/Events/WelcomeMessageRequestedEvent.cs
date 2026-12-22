using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when an administrator added an account without a password, and again each time they ask
/// for its welcome message to be sent once more. The message itself carries no secret.
/// </summary>
public record WelcomeMessageRequestedEvent(
    Guid UserId,
    Guid RequestedBy) : IDomainEvent;
