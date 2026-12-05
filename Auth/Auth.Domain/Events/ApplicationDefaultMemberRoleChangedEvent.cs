using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised by an application when its default role for new members is set, replaced or cleared
/// (OI-293 P3). Every person who enters the application while it is open to everyone receives
/// that role once, so each change earns its own audit line rather than disappearing inside a
/// settings save.
/// </summary>
/// <param name="EventId">This event's identifier.</param>
/// <param name="ApplicationId">The application whose default role changed.</param>
/// <param name="ApplicationCode">The application's code, for the audit line.</param>
/// <param name="PreviousRoleId">The role named before the change, or null when none was.</param>
/// <param name="RoleId">The role named now, or null when the setting was cleared.</param>
/// <param name="TriggeredBy">The administrator who saved the change.</param>
/// <param name="OccurredAt">When the change was made.</param>
public record ApplicationDefaultMemberRoleChangedEvent(
    Guid EventId,
    Guid ApplicationId,
    string ApplicationCode,
    Guid? PreviousRoleId,
    Guid? RoleId,
    Guid TriggeredBy,
    DateTimeOffset OccurredAt) : IDomainEvent;
