using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when an administrator opened an application to an actor application (OI-293, OAuth
/// token exchange): the actor may now act there for its own signed-in users, each with that
/// person's own permissions in the target. Raised only when the opening was stored now, never
/// for a pair that was already open.
/// </summary>
/// <param name="EventId">Generated once, when the event is created.</param>
/// <param name="TargetApplicationId">The application that opened itself.</param>
/// <param name="TargetApplicationCode">The target's code, for the audit row.</param>
/// <param name="ActorApplicationId">The application allowed to act there.</param>
/// <param name="ActorApplicationCode">The actor's code, for the audit row.</param>
/// <param name="RequestsPerMinutePerPerson">
/// The rate limit the pair was opened with (OI-309, owner decision D-309-1 (b)); null for no limit.
/// </param>
/// <param name="TriggeredBy">The administrator who opened it.</param>
/// <param name="OccurredAt">When the opening was stored.</param>
public sealed record ApplicationDelegationOpenedEvent(
    Guid EventId,
    Guid TargetApplicationId,
    string TargetApplicationCode,
    Guid ActorApplicationId,
    string? ActorApplicationCode,
    int? RequestsPerMinutePerPerson,
    Guid? TriggeredBy,
    DateTimeOffset OccurredAt) : IDomainEvent;
