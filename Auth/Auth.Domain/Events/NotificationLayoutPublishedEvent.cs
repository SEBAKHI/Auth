using Auth.Domain.Enums;
using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>Raised when a notification layout's draft went live: every email of its scope is wrapped in it from now on.</summary>
/// <param name="EventId">Generated once, when the event is created.</param>
/// <param name="NotificationLayoutId">The published layout.</param>
/// <param name="ApplicationId">Its application; null for the channel's global layout.</param>
/// <param name="Channel">The channel it wraps.</param>
/// <param name="Name">Its name when it was published.</param>
/// <param name="TriggeredBy">The administrator who published it.</param>
/// <param name="OccurredAt">When it went live.</param>
public sealed record NotificationLayoutPublishedEvent(
    Guid EventId,
    Guid NotificationLayoutId,
    Guid? ApplicationId,
    NotificationChannelType Channel,
    string Name,
    Guid? TriggeredBy,
    DateTimeOffset OccurredAt) : IDomainEvent;
