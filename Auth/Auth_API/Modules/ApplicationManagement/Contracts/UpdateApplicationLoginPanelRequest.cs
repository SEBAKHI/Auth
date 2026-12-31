namespace Auth_API.Modules.ApplicationManagement.Contracts;

/// <summary>
/// Request to show or hide the panel beside the sign-in form of an application's pages, and to
/// choose whether the platform's logo stands on them while it is hidden. A field left out, or
/// null, stays as it is: a caller names only what it changes, so a page opened earlier cannot
/// put back what another administrator changed since.
/// </summary>
/// <param name="Shown">
/// True: the application's pages have the panel, filled by its active design, else the
/// platform's, or plain. False: they have none, and the form takes the whole page.
/// </param>
/// <param name="PlatformLogoShown">
/// Whether the platform's logo stands in the corner of the pages while they have no panel. Kept,
/// and without effect, while the panel is shown.
/// </param>
public record UpdateApplicationLoginPanelRequest(bool? Shown = null, bool? PlatformLogoShown = null);
