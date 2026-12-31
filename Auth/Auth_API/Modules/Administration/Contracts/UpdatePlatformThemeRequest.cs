using Auth.Application.Features.Applications.UpdateApplicationAppearance;
using Auth.Domain.ValueObjects;

namespace Auth_API.Modules.Administration.Contracts;

/// <summary>
/// Request to replace the platform appearance: the selections of shadcn/ui's
/// theme builder (https://ui.shadcn.com/create).
/// </summary>
/// <param name="Base">Base colour: neutral, stone, zinc, mauve, olive, mist, taupe, or custom.</param>
/// <param name="Theme">Theme: the chosen base colour itself, a colourful theme (amber … yellow), or custom.</param>
/// <param name="Chart">Chart colour: the same choices as the theme.</param>
/// <param name="Radius">Corner radius: default, none, small, medium or large.</param>
/// <param name="MenuAccent">Highlighted menu item colour: subtle or bold.</param>
/// <param name="ControlSize">Height of every control: compact (32px), default (36px), comfortable (40px), or custom (28–56px).</param>
/// <param name="TableRowHeight">Height of a table row: compact (40px), default (44px), comfortable (48px), or custom (32–72px); never lower than the control height.</param>
/// <param name="HeaderIconSize">
/// Size of the header's icon buttons and avatar in the console and the accounts app: small
/// (icon 16px, button and avatar 36px) or default (24px, 40px). Left out, default. The
/// platform's appearance only: an application's appearance ignores it.
/// </param>
/// <param name="Card">Colour of cards: custom, with both modes. Left out, cards follow the base colour.</param>
/// <param name="CardBorder">
/// Colour of the border of cards and of the tables' frame: custom, with both modes. Left out, it
/// is automatic: the faint line of the base colour.
/// </param>
/// <param name="Sidebar">
/// Colour of the side menu of the console and the account pages: custom, with both modes. Left
/// out, it follows the base colour. The platform's appearance only.
/// </param>
/// <param name="SidebarActive">
/// Colour of the side menu's selected item: custom, with both modes. Left out, it is the menu's
/// hover colour. The platform's appearance only.
/// </param>
/// <param name="ControlSizeTablet">Height of every control on a tablet (768 to 1023px wide), as ControlSize. Left out, the computer's.</param>
/// <param name="ControlSizePhone">Height of every control on a phone (under 768px wide), as ControlSize. Left out, the computer's.</param>
/// <param name="TableRowHeightTablet">Height of a table row on a tablet, as TableRowHeight; never lower than its controls. Left out, the computer's, raised to its controls.</param>
/// <param name="TableRowHeightPhone">Height of a table row on a phone, as TableRowHeight; never lower than its controls. Left out, the computer's, raised to its controls.</param>
public record UpdatePlatformThemeRequest(
    ThemeColorChoiceRequest? Base,
    ThemeColorChoiceRequest? Theme,
    ThemeColorChoiceRequest? Chart,
    string? Radius,
    string? MenuAccent,
    ThemeSizeChoiceRequest? ControlSize,
    ThemeSizeChoiceRequest? TableRowHeight,
    string? HeaderIconSize = null,
    ThemeColorChoiceRequest? Card = null,
    ThemeColorChoiceRequest? CardBorder = null,
    ThemeColorChoiceRequest? Sidebar = null,
    ThemeColorChoiceRequest? SidebarActive = null,
    ThemeSizeChoiceRequest? ControlSizeTablet = null,
    ThemeSizeChoiceRequest? ControlSizePhone = null,
    ThemeSizeChoiceRequest? TableRowHeightTablet = null,
    ThemeSizeChoiceRequest? TableRowHeightPhone = null);

/// <summary>
/// One colour choice of the platform appearance.
/// </summary>
/// <param name="Preset">A registry name, or "custom".</param>
/// <param name="Light">For "custom": the light-mode colour as #rrggbb. Ignored otherwise.</param>
/// <param name="Dark">For "custom": the dark-mode colour as #rrggbb. Ignored otherwise.</param>
public record ThemeColorChoiceRequest(string? Preset, string? Light = null, string? Dark = null);

/// <summary>
/// One size choice of the platform appearance.
/// </summary>
/// <param name="Preset">compact, default, comfortable, or "custom".</param>
/// <param name="Px">For "custom": the height in whole pixels. Ignored otherwise.</param>
public record ThemeSizeChoiceRequest(string? Preset, int? Px = null);

/// <summary>
/// The appearance requests as the commands take them: the platform's, and an application's,
/// which carries the same choices.
/// </summary>
public static class ThemeRequestMapping
{
    /// <summary>A colour choice, or null when none was sent (the command reports it).</summary>
    public static ThemeColorChoice? ToChoice(this ThemeColorChoiceRequest? request) =>
        request?.Preset is null ? null : new ThemeColorChoice(request.Preset, request.Light, request.Dark);

    /// <summary>A size choice, or null when none was sent (the command reports it).</summary>
    public static ThemeSizeChoice? ToSize(this ThemeSizeChoiceRequest? request) =>
        request?.Preset is null ? null : new ThemeSizeChoice(request.Preset, request.Px);

    /// <summary>
    /// The choices that may be left out, each to the member of its own name. One that is sent
    /// without its preset is passed on for the command to refuse, never read as left out.
    /// </summary>
    public static ThemeOptionalChoices ToOptional(this UpdatePlatformThemeRequest request) => new()
    {
        Card = request.Card.ToOptionalChoice(),
        CardBorder = request.CardBorder.ToOptionalChoice(),
        Sidebar = request.Sidebar.ToOptionalChoice(),
        SidebarActive = request.SidebarActive.ToOptionalChoice(),
        ControlSizeTablet = request.ControlSizeTablet.ToOptionalSize(),
        ControlSizePhone = request.ControlSizePhone.ToOptionalSize(),
        TableRowHeightTablet = request.TableRowHeightTablet.ToOptionalSize(),
        TableRowHeightPhone = request.TableRowHeightPhone.ToOptionalSize(),
    };

    private static ThemeColorChoice? ToOptionalChoice(this ThemeColorChoiceRequest? request) =>
        request is null ? null : new ThemeColorChoice(request.Preset ?? string.Empty, request.Light, request.Dark);

    private static ThemeSizeChoice? ToOptionalSize(this ThemeSizeChoiceRequest? request) =>
        request is null ? null : new ThemeSizeChoice(request.Preset ?? string.Empty, request.Px);

    /// <summary>Every choice of an appearance, unvalidated.</summary>
    public static ThemeChoices ToChoices(this UpdatePlatformThemeRequest request) => new(
        request.Base.ToChoice(),
        request.Theme.ToChoice(),
        request.Chart.ToChoice(),
        request.Radius,
        request.MenuAccent,
        request.ControlSize.ToSize(),
        request.TableRowHeight.ToSize(),
        request.ToOptional());
}
