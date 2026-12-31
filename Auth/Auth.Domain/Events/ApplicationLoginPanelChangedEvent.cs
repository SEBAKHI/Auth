using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when an application's sign-in pages were given or lost their panel, or when the
/// platform's logo was shown or hidden on those pages while they have none. One save may change
/// both.
/// </summary>
/// <param name="EventId">Generated once, when the event is created.</param>
/// <param name="ApplicationId">The application whose sign-in pages changed.</param>
/// <param name="ApplicationCode">Its code (<c>client_id</c>).</param>
/// <param name="ShownBefore">Whether the panel was shown before the save.</param>
/// <param name="ShownAfter">Whether the panel is shown after the save.</param>
/// <param name="PlatformLogoShownBefore">Whether the platform's logo was shown without a panel before the save.</param>
/// <param name="PlatformLogoShownAfter">Whether the platform's logo is shown without a panel after the save.</param>
/// <param name="TriggeredBy">The administrator who saved it.</param>
/// <param name="OccurredAt">When the change was stored.</param>
public sealed record ApplicationLoginPanelChangedEvent(
    Guid EventId,
    Guid ApplicationId,
    string ApplicationCode,
    bool ShownBefore,
    bool ShownAfter,
    bool PlatformLogoShownBefore,
    bool PlatformLogoShownAfter,
    Guid? TriggeredBy,
    DateTimeOffset OccurredAt) : IDomainEvent;
