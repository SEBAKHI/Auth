using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>Raised when a test message left the platform: an administrator chose its text and its address.</summary>
/// <param name="EventId">Generated once, when the event is created.</param>
/// <param name="NotificationTemplateId">The template it was made from.</param>
/// <param name="ApplicationId">Its application; null for a global template.</param>
/// <param name="VersionNumber">The version sent, a draft included.</param>
/// <param name="LanguageCode">The language sent.</param>
/// <param name="RecipientEmail">The address it went to.</param>
/// <param name="Subject">Its subject as it went out: a draft can be edited afterwards.</param>
/// <param name="TriggeredBy">The administrator who sent it.</param>
/// <param name="OccurredAt">When it left.</param>
public sealed record NotificationTestSentEvent(
    Guid EventId,
    Guid NotificationTemplateId,
    Guid? ApplicationId,
    int VersionNumber,
    string LanguageCode,
    string RecipientEmail,
    string Subject,
    Guid? TriggeredBy,
    DateTimeOffset OccurredAt) : IDomainEvent;
