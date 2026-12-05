using Auth.Domain.Enums;
using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised by an application when an update changes who may sign in to it: opened to everyone
/// or restricted to invited people (OI-293 P3, review F1). Opening an application is what
/// starts handing out its default role for members and lets anyone create an organization
/// through it, so each change earns its own audit line, naming who made it and when.
/// </summary>
/// <param name="EventId">This event's identifier.</param>
/// <param name="ApplicationId">The application whose access mode changed.</param>
/// <param name="ApplicationCode">The application's code, for the audit line.</param>
/// <param name="PreviousAccessMode">The access mode before the change.</param>
/// <param name="AccessMode">The access mode as it now stands.</param>
/// <param name="TriggeredBy">The administrator who saved the change.</param>
/// <param name="OccurredAt">When the change was made.</param>
public record ApplicationAccessModeChangedEvent(
    Guid EventId,
    Guid ApplicationId,
    string ApplicationCode,
    ApplicationAccessMode PreviousAccessMode,
    ApplicationAccessMode AccessMode,
    Guid TriggeredBy,
    DateTimeOffset OccurredAt) : IDomainEvent;
