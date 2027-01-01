using System.Text.RegularExpressions;
using Auth.Domain.Constants;
using Auth.Domain.Errors;
using ErrorOr;

namespace Auth.Domain.ValueObjects;

/// <summary>
/// One of the three colour choices of the platform appearance: a name from
/// <see cref="ThemePresets"/>, or <see cref="ThemePresets.Custom"/> with one
/// <c>#rrggbb</c> colour per mode.
/// </summary>
/// <param name="Preset">A registry name, or <see cref="ThemePresets.Custom"/>.</param>
/// <param name="Light">The light-mode colour; set exactly when the preset is custom.</param>
/// <param name="Dark">The dark-mode colour; set exactly when the preset is custom.</param>
public sealed record ThemeColorChoice(string Preset, string? Light = null, string? Dark = null)
{
    /// <summary>Gets whether the administrator picked the colours themselves.</summary>
    public bool IsCustom => Preset == ThemePresets.Custom;
}

/// <summary>
/// One of the two size choices of the platform appearance (the control height
/// and the table row height): a step from <see cref="ThemePresets.Sizes"/>, or
/// <see cref="ThemePresets.Custom"/> with a height in pixels.
/// </summary>
/// <remarks>
/// A choice on its own is only what was asked for; <see cref="PlatformTheme.Create"/>
/// is what accepts or refuses it, because what a choice may be depends on
/// which size it is and, for a row, on the control height chosen beside it.
/// A choice held by a <see cref="PlatformTheme"/> is always a valid one.
/// </remarks>
public sealed record ThemeSizeChoice
{
    /// <summary>The size of an installation nobody has customised.</summary>
    public static readonly ThemeSizeChoice Default = new(ThemePresets.DefaultSize);

    /// <summary>Initializes a size choice.</summary>
    /// <param name="preset">A step name, or <see cref="ThemePresets.Custom"/>.</param>
    /// <param name="px">The height in pixels; meaningful only when the preset is custom.</param>
    public ThemeSizeChoice(string preset, int? px = null)
    {
        Preset = preset;
        Px = px;
    }

    /// <summary>Gets a step name, or <see cref="ThemePresets.Custom"/>.</summary>
    public string Preset { get; }

    /// <summary>Gets the height in pixels; set exactly when the preset is custom.</summary>
    public int? Px { get; }

    /// <summary>Gets whether the administrator typed the height themselves.</summary>
    public bool IsCustom => Preset == ThemePresets.Custom;
}

/// <summary>
/// The choices an appearance may leave unmade. Absent is a meaning, not a gap:
/// a colour follows the base colour as it always did, and a height of a narrower
/// device follows the computer's. As a request carries them they are unvalidated;
/// those held by a <see cref="PlatformTheme"/> are always valid ones.
/// </summary>
/// <remarks>
/// Set by name on purpose: four colours and four sizes of one type each, side
/// by side, are swapped by position without a compiler noticing.
/// </remarks>
public sealed record ThemeOptionalChoices
{
    /// <summary>None of them made: the appearance as it was before they existed.</summary>
    public static readonly ThemeOptionalChoices None = new();

    /// <summary>Gets the colour of everything painted as a card.</summary>
    public ThemeColorChoice? Card { get; init; }

    /// <summary>Gets the colour of the outline of everything painted as a card, and of the tables' frame.</summary>
    public ThemeColorChoice? CardBorder { get; init; }

    /// <summary>Gets the colour of the side menu of the console and the account pages.</summary>
    public ThemeColorChoice? Sidebar { get; init; }

    /// <summary>Gets the colour of the selected item of the side menu.</summary>
    public ThemeColorChoice? SidebarActive { get; init; }

    /// <summary>Gets the height of every control on a tablet.</summary>
    public ThemeSizeChoice? ControlSizeTablet { get; init; }

    /// <summary>Gets the height of every control on a phone.</summary>
    public ThemeSizeChoice? ControlSizePhone { get; init; }

    /// <summary>Gets the height of a table row on a tablet.</summary>
    public ThemeSizeChoice? TableRowHeightTablet { get; init; }

    /// <summary>Gets the height of a table row on a phone.</summary>
    public ThemeSizeChoice? TableRowHeightPhone { get; init; }
}

/// <summary>
/// The platform's appearance: the selections of shadcn/ui's theme builder
/// (https://ui.shadcn.com/create) that both front-end apps render for every
/// visitor, including the anonymous sign-in pages, the height of every
/// control and of a table row, and the size of the header's icon buttons.
/// </summary>
/// <remarks>
/// Only names, <c>#rrggbb</c> colours and whole pixel counts within fixed
/// bounds are ever accepted, so a stored value can select a palette but never
/// write CSS: the console derives every colour value from its own copy of the
/// registry.
/// </remarks>
public sealed partial record PlatformTheme
{
    /// <summary>Slot names, used in error arguments and the stored form.</summary>
    public const string BaseSlot = "base";
    public const string ThemeSlot = "theme";
    public const string ChartSlot = "chart";
    public const string ControlSizeSlot = "controlSize";
    public const string TableRowHeightSlot = "tableRowHeight";
    public const string HeaderIconSizeSlot = "headerIconSize";
    public const string CardSlot = "card";
    public const string CardBorderSlot = "cardBorder";
    public const string SidebarSlot = "sidebar";
    public const string SidebarActiveSlot = "sidebarActive";
    public const string ControlSizeTabletSlot = "controlSizeTablet";
    public const string ControlSizePhoneSlot = "controlSizePhone";
    public const string TableRowHeightTabletSlot = "tableRowHeightTablet";
    public const string TableRowHeightPhoneSlot = "tableRowHeightPhone";

    /// <summary>The appearance of an installation nobody has customised.</summary>
    public static readonly PlatformTheme Default = new(
        new ThemeColorChoice(ThemePresets.DefaultBaseColor),
        new ThemeColorChoice(ThemePresets.DefaultTheme),
        new ThemeColorChoice(ThemePresets.DefaultChartColor),
        ThemePresets.DefaultRadius,
        ThemePresets.DefaultMenuAccent,
        ThemeSizeChoice.Default,
        ThemeSizeChoice.Default,
        ThemePresets.DefaultHeaderIconSize,
        ThemeOptionalChoices.None);

    private PlatformTheme(
        ThemeColorChoice baseColor,
        ThemeColorChoice theme,
        ThemeColorChoice chart,
        string radius,
        string menuAccent,
        ThemeSizeChoice controlSize,
        ThemeSizeChoice tableRowHeight,
        string headerIconSize,
        ThemeOptionalChoices optional)
    {
        Base = baseColor;
        Theme = theme;
        Chart = chart;
        Radius = radius;
        MenuAccent = menuAccent;
        ControlSize = controlSize;
        TableRowHeight = tableRowHeight;
        HeaderIconSize = headerIconSize;
        Optional = optional;
    }

    /// <summary>Gets the base colour: backgrounds, cards, borders and muted text.</summary>
    public ThemeColorChoice Base { get; }

    /// <summary>Gets the theme: primary buttons and links.</summary>
    public ThemeColorChoice Theme { get; }

    /// <summary>Gets the chart colour: the five series colours of every chart.</summary>
    public ThemeColorChoice Chart { get; }

    /// <summary>Gets the corner radius step.</summary>
    public string Radius { get; }

    /// <summary>Gets how a highlighted menu item is coloured.</summary>
    public string MenuAccent { get; }

    /// <summary>Gets the height of every control: buttons, inputs, selects, toggles…</summary>
    public ThemeSizeChoice ControlSize { get; }

    /// <summary>Gets the height of a table row holding one line of text.</summary>
    public ThemeSizeChoice TableRowHeight { get; }

    /// <summary>
    /// Gets the size of the icon buttons and the avatar in the header of the
    /// console and the accounts app: a name from <see cref="ThemePresets.HeaderIconSizes"/>.
    /// Only the platform's appearance uses it; an application's sign-in pages
    /// have no header, so an application's appearance always holds the default.
    /// </summary>
    public string HeaderIconSize { get; }

    /// <summary>Gets the choices this appearance may leave unmade.</summary>
    public ThemeOptionalChoices Optional { get; }

    /// <summary>Gets the control height in pixels.</summary>
    public int ControlHeightPx => HeightPx(ControlSize, ThemePresets.ControlHeightsPx);

    /// <summary>Gets the table row height in pixels.</summary>
    public int TableRowHeightPx => HeightPx(TableRowHeight, ThemePresets.TableRowHeightsPx);

    /// <summary>Gets the control height in force on a tablet, in pixels.</summary>
    public int ControlHeightTabletPx => ControlInForcePx(Optional.ControlSizeTablet, ControlSize);

    /// <summary>Gets the control height in force on a phone, in pixels.</summary>
    public int ControlHeightPhonePx => ControlInForcePx(Optional.ControlSizePhone, ControlSize);

    /// <summary>Gets the table row height in force on a tablet, in pixels.</summary>
    public int TableRowHeightTabletPx =>
        RowInForcePx(Optional.TableRowHeightTablet, TableRowHeight, ControlHeightTabletPx);

    /// <summary>Gets the table row height in force on a phone, in pixels.</summary>
    public int TableRowHeightPhonePx =>
        RowInForcePx(Optional.TableRowHeightPhone, TableRowHeight, ControlHeightPhonePx);

    /// <summary>
    /// Validates an appearance and returns it in canonical form: colours in
    /// lower case, and no colours or pixels kept on a choice that is not custom.
    /// </summary>
    /// <param name="headerIconSize">
    /// The header icon size. Callers that offer no such choice (an application's
    /// appearance, a stored appearance saved before it existed) leave it out and
    /// get the default; an explicit null or an unknown name is refused.
    /// </param>
    /// <param name="optional">The choices that may be left unmade; null makes none of them.</param>
    public static ErrorOr<PlatformTheme> Create(
        ThemeColorChoice? baseColor,
        ThemeColorChoice? theme,
        ThemeColorChoice? chart,
        string? radius,
        string? menuAccent,
        ThemeSizeChoice? controlSize,
        ThemeSizeChoice? tableRowHeight,
        string? headerIconSize = ThemePresets.DefaultHeaderIconSize,
        ThemeOptionalChoices? optional = null)
    {
        var errors = new List<Error>();

        var normalizedBase = Normalize(BaseSlot, baseColor, ThemePresets.BaseColors.Contains, _ => true, errors);
        var baseName = normalizedBase?.Preset ?? string.Empty;
        bool AvailableForBase(string name) => ThemePresets.IsAvailableForBase(name, baseName);
        var normalizedTheme = Normalize(ThemeSlot, theme, IsRegistryName, AvailableForBase, errors);
        var normalizedChart = Normalize(ChartSlot, chart, IsRegistryName, AvailableForBase, errors);

        if (radius is null || !ThemePresets.Radii.Contains(radius))
        {
            errors.Add(SystemSettingsErrors.ThemeUnknownRadius(radius ?? string.Empty));
        }

        if (menuAccent is null || !ThemePresets.MenuAccents.Contains(menuAccent))
        {
            errors.Add(SystemSettingsErrors.ThemeUnknownMenuAccent(menuAccent ?? string.Empty));
        }

        if (headerIconSize is null || !ThemePresets.HeaderIconSizes.Contains(headerIconSize))
        {
            errors.Add(SystemSettingsErrors.ThemeUnknownHeaderIconSize(headerIconSize ?? string.Empty));
        }

        ThemeSizeChoice? Control(string slot, ThemeSizeChoice? choice) =>
            NormalizeSize(slot, choice, ThemePresets.MinControlHeightPx, ThemePresets.MaxControlHeightPx, errors);
        ThemeSizeChoice? Row(string slot, ThemeSizeChoice? choice) =>
            NormalizeSize(slot, choice, ThemePresets.MinTableRowHeightPx, ThemePresets.MaxTableRowHeightPx, errors);
        // No registry behind these four: a colour per mode, or left unmade.
        ThemeColorChoice? Surface(string slot, ThemeColorChoice? choice) =>
            choice is null ? null : Normalize(slot, choice, _ => false, _ => true, errors);

        optional ??= ThemeOptionalChoices.None;
        var normalizedControl = Control(ControlSizeSlot, controlSize);
        var normalizedRow = Row(TableRowHeightSlot, tableRowHeight);
        var normalizedOptional = new ThemeOptionalChoices
        {
            Card = Surface(CardSlot, optional.Card),
            CardBorder = Surface(CardBorderSlot, optional.CardBorder),
            Sidebar = Surface(SidebarSlot, optional.Sidebar),
            SidebarActive = Surface(SidebarActiveSlot, optional.SidebarActive),
            ControlSizeTablet = optional.ControlSizeTablet is null
                ? null
                : Control(ControlSizeTabletSlot, optional.ControlSizeTablet),
            ControlSizePhone = optional.ControlSizePhone is null
                ? null
                : Control(ControlSizePhoneSlot, optional.ControlSizePhone),
            TableRowHeightTablet = optional.TableRowHeightTablet is null
                ? null
                : Row(TableRowHeightTabletSlot, optional.TableRowHeightTablet),
            TableRowHeightPhone = optional.TableRowHeightPhone is null
                ? null
                : Row(TableRowHeightPhoneSlot, optional.TableRowHeightPhone),
        };

        RefuseARowBelowTheControls(TableRowHeightSlot, normalizedRow, normalizedControl, errors);
        RefuseARowBelowTheControls(
            TableRowHeightTabletSlot,
            normalizedOptional.TableRowHeightTablet,
            optional.ControlSizeTablet is null ? normalizedControl : normalizedOptional.ControlSizeTablet,
            errors);
        RefuseARowBelowTheControls(
            TableRowHeightPhoneSlot,
            normalizedOptional.TableRowHeightPhone,
            optional.ControlSizePhone is null ? normalizedControl : normalizedOptional.ControlSizePhone,
            errors);

        if (errors.Count > 0)
        {
            return errors;
        }

        return new PlatformTheme(
            normalizedBase!,
            normalizedTheme!,
            normalizedChart!,
            radius!,
            menuAccent!,
            normalizedControl!,
            normalizedRow!,
            headerIconSize!,
            normalizedOptional);
    }

    /// <summary>
    /// The owner's rule, asked per device: a table row is never lower than a
    /// control. (A row holding a control is always taller than the setting
    /// anyway: the cell pads the control as it pads a line of text.) A row left
    /// unmade is never a reason to refuse, because <see cref="RowInForcePx"/>
    /// raises it; nor is a height already refused for itself.
    /// </summary>
    private static void RefuseARowBelowTheControls(
        string rowSlot, ThemeSizeChoice? row, ThemeSizeChoice? control, List<Error> errors)
    {
        if (row is null || control is null)
        {
            return;
        }

        var controlPx = HeightPx(control, ThemePresets.ControlHeightsPx);
        var rowPx = HeightPx(row, ThemePresets.TableRowHeightsPx);
        if (rowPx < controlPx)
        {
            errors.Add(SystemSettingsErrors.ThemeRowHeightBelowControlHeight(rowPx, controlPx, rowSlot));
        }
    }

    private static int ControlInForcePx(ThemeSizeChoice? own, ThemeSizeChoice computer) =>
        HeightPx(own ?? computer, ThemePresets.ControlHeightsPx);

    /// <summary>
    /// A device's row height: its own, or the computer's raised to that device's
    /// controls, so a taller control on a phone never needs a row chosen beside it.
    /// </summary>
    private static int RowInForcePx(ThemeSizeChoice? own, ThemeSizeChoice computer, int controlPx) =>
        own is null
            ? Math.Max(HeightPx(computer, ThemePresets.TableRowHeightsPx), controlPx)
            : HeightPx(own, ThemePresets.TableRowHeightsPx);

    private static ThemeSizeChoice? NormalizeSize(
        string slot,
        ThemeSizeChoice? choice,
        int minPx,
        int maxPx,
        List<Error> errors)
    {
        if (choice is null || string.IsNullOrEmpty(choice.Preset))
        {
            errors.Add(SystemSettingsErrors.ThemeUnknownSize(slot, string.Empty));
            return null;
        }

        if (choice.IsCustom)
        {
            if (choice.Px is not int px || px < minPx || px > maxPx)
            {
                errors.Add(SystemSettingsErrors.ThemeCustomSizeOutOfRange(slot, minPx, maxPx));
                return null;
            }

            return new ThemeSizeChoice(ThemePresets.Custom, px);
        }

        if (!ThemePresets.Sizes.Contains(choice.Preset))
        {
            errors.Add(SystemSettingsErrors.ThemeUnknownSize(slot, choice.Preset));
            return null;
        }

        // Pixels sent alongside a step are leftovers of a custom height the
        // administrator switched away from; they mean nothing.
        return new ThemeSizeChoice(choice.Preset);
    }

    private static int HeightPx(ThemeSizeChoice choice, IReadOnlyList<int> scale) =>
        choice.Px ?? ThemePresets.HeightOfStepPx(scale, choice.Preset)
            ?? throw new InvalidOperationException($"'{choice.Preset}' is not a size step.");

    private static ThemeColorChoice? Normalize(
        string slot,
        ThemeColorChoice? choice,
        Func<string, bool> isKnownPreset,
        Func<string, bool> isAllowedPreset,
        List<Error> errors)
    {
        if (choice is null || string.IsNullOrEmpty(choice.Preset))
        {
            errors.Add(SystemSettingsErrors.ThemeChoiceRequired(slot));
            return null;
        }

        if (choice.IsCustom)
        {
            if (!IsHexColor(choice.Light) || !IsHexColor(choice.Dark))
            {
                errors.Add(SystemSettingsErrors.ThemeCustomColorInvalid(slot));
                return null;
            }

            return new ThemeColorChoice(
                ThemePresets.Custom,
                choice.Light!.ToLowerInvariant(),
                choice.Dark!.ToLowerInvariant());
        }

        if (!isKnownPreset(choice.Preset))
        {
            errors.Add(SystemSettingsErrors.ThemeUnknownColor(slot, choice.Preset));
            return null;
        }

        if (!isAllowedPreset(choice.Preset))
        {
            // A monochrome theme of a base colour other than the one chosen
            // (or of any base, when the base is custom).
            errors.Add(SystemSettingsErrors.ThemeColorUnavailableForBase(slot, choice.Preset));
            return null;
        }

        // Colours sent alongside a registry name are leftovers of a custom
        // choice the administrator switched away from; they mean nothing.
        return new ThemeColorChoice(choice.Preset);
    }

    private static bool IsRegistryName(string name) =>
        ThemePresets.BaseColors.Contains(name) || ThemePresets.AccentColors.Contains(name);

    private static bool IsHexColor(string? value) => value is not null && HexColor().IsMatch(value);

    [GeneratedRegex(@"^#[0-9a-fA-F]{6}\z")]
    private static partial Regex HexColor();
}
