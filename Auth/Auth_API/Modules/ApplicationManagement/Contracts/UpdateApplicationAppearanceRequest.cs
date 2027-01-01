using Auth_API.Modules.Administration.Contracts;

namespace Auth_API.Modules.ApplicationManagement.Contracts;

/// <summary>
/// Request to switch an application's own appearance on or off, and to save it. While it is on,
/// the accounts pages the application sends people to show it in place of the platform's
/// appearance, except for the choices it leaves to the platform.
/// </summary>
/// <param name="Enabled">Whether the application's appearance replaces the platform's.</param>
/// <param name="Theme">
/// The appearance, with the same choices and rules as the platform's. Required when
/// <paramref name="Enabled"/> is true; when false it may be left out, and the saved one is kept.
/// </param>
public record UpdateApplicationAppearanceRequest(bool Enabled, UpdatePlatformThemeRequest? Theme)
{
    /// <summary>
    /// The choices of the theme that are the application's own, by name: base, theme, chart,
    /// card, cardBorder, radius, menuAccent, and heights (all six together). The rest follow the
    /// platform's appearance; the values sent for them are kept for when it cannot be read. Left
    /// out, every choice is the application's own. Without a theme it has no effect.
    /// </summary>
    public IReadOnlyList<string?>? OwnChoices { get; init; }
}
