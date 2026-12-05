using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when an administrator closed an application to an actor application (OI-293, OAuth
/// token exchange): from now on the actor obtains no new token for that application. Raised only
/// when an open pair was removed now, never for one that was already closed.
/// </summary>
/// <param name="EventId">Generated once, when the event is created.</param>
/// <param name="TargetApplicationId">The application that closed itself.</param>
/// <param name="TargetApplicationCode">The target's code, for the audit row.</param>
/// <param name="ActorApplicationId">The application that may no longer act there.</param>
/// <param name="ActorApplicationCode">The actor's code, for the audit row; null when it is gone.</param>
/// <param name="TriggeredBy">The administrator who closed it.</param>
/// <param name="OccurredAt">When the pair was removed.</param>
public sealed record ApplicationDelegationClosedEvent(
    Guid EventId,
    Guid TargetApplicationId,
    string TargetApplicationCode,
    Guid ActorApplicationId,
    string? ActorApplicationCode,
    Guid? TriggeredBy,
    DateTimeOffset OccurredAt) : IDomainEvent;
