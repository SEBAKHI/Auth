using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when an administrator changed the rate limit of an open delegation pair (OI-309): how
/// many requests the actor's server may send the target for one person in one minute. Raised only
/// when the stored value changed now, never for the same value again.
/// </summary>
/// <param name="EventId">Generated once, when the event is created.</param>
/// <param name="TargetApplicationId">The application whose limit changed.</param>
/// <param name="TargetApplicationCode">The target's code, for the audit row.</param>
/// <param name="ActorApplicationId">The application the limit applies to.</param>
/// <param name="ActorApplicationCode">The actor's code, for the audit row; null when its row is gone.</param>
/// <param name="RequestsPerMinutePerPersonBefore">The limit before the change; null for no limit.</param>
/// <param name="RequestsPerMinutePerPersonAfter">The limit after the change; null for no limit.</param>
/// <param name="TriggeredBy">The administrator who changed it.</param>
/// <param name="OccurredAt">When the change was stored.</param>
public sealed record ApplicationDelegationRequestLimitChangedEvent(
    Guid EventId,
    Guid TargetApplicationId,
    string TargetApplicationCode,
    Guid ActorApplicationId,
    string? ActorApplicationCode,
    int? RequestsPerMinutePerPersonBefore,
    int? RequestsPerMinutePerPersonAfter,
    Guid? TriggeredBy,
    DateTimeOffset OccurredAt) : IDomainEvent;
