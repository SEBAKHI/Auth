using Auth.Domain.Enums;
using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>Raised when a notification template was deleted, with all its versions.</summary>
/// <param name="EventId">Generated once, when the event is created.</param>
/// <param name="NotificationTemplateId">The deleted template.</param>
/// <param name="ApplicationId">Its application, null for a template of the whole platform.</param>
/// <param name="Channel">The channel it was for.</param>
/// <param name="TypeCode">The notification type it was for: with the channel, the only trace left of it.</param>
/// <param name="TriggeredBy">The administrator who deleted it.</param>
/// <param name="OccurredAt">When it was removed.</param>
public sealed record NotificationTemplateDeletedEvent(
    Guid EventId,
    Guid NotificationTemplateId,
    Guid? ApplicationId,
    NotificationChannelType Channel,
    string TypeCode,
    Guid? TriggeredBy,
    DateTimeOffset OccurredAt) : IDomainEvent;
