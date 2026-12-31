using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;

namespace Auth.Application.DTOs;

/// <summary>
/// Data transfer object for the full platform settings (admin view).
/// </summary>
public class PlatformSettingsDto
{
    public string PlatformName { get; set; } = string.Empty;

    /// <summary>
    /// Public URL of the uploaded light-mode logo, or null when no logo is set.
    /// </summary>
    public string? LogoUrl { get; set; }

    /// <summary>
    /// Public URL of the uploaded dark-mode logo, or null when no dark-mode
    /// logo is set (clients fall back to the light-mode logo).
    /// </summary>
    public string? LogoUrlDark { get; set; }

    /// <summary>
    /// Public URL of the uploaded favicon, or null when no favicon is set
    /// (clients fall back to the theme logo, then the default icon).
    /// </summary>
    public string? FaviconUrl { get; set; }

    /// <summary>
    /// The platform appearance: base colour, theme, chart colour, radius and
    /// menu accent. Always present; an installation nobody has customised
    /// returns the shipped preset.
    /// </summary>
    public PlatformThemeDto Theme { get; set; } = PlatformThemeDto.From(PlatformTheme.Default);

    /// <summary>
    /// The height in pixels the logo is shown at on the sign-in pages, or null while none is
    /// chosen (<see cref="LogoHeights.PlatformDefaultPx"/> applies).
    /// </summary>
    public int? LogoHeightPx { get; set; }

    /// <summary>The platform's own fonts: heading and body, each absent while the shipped one is used.</summary>
    public PlatformFontsDto Fonts { get; set; } = new();

    /// <summary>
    /// The language codes hidden from the language menus of both apps, in the order the menus
    /// list them; empty when every language is shown. Never <c>en</c>.
    /// </summary>
    public IReadOnlyList<string> HiddenLanguages { get; set; } = [];

    /// <summary>Whether the sign-in pages have the panel beside the form.</summary>
    public bool LoginPanelShown { get; set; } = true;

    public DateTime? ModifiedAt { get; set; }
    public Guid? ModifiedBy { get; set; }
    public string? ModifiedByName { get; set; }

    /// <summary>
    /// The admin view of <paramref name="settings"/>: every handler that answers with the
    /// settings builds it here, so none of them can leave a field out.
    /// </summary>
    /// <param name="settings">The stored settings.</param>
    /// <param name="imageUrlComposer">Composes the stored image keys into public URLs.</param>
    /// <param name="modifierNames">Display names by user id, for the last modifier.</param>
    public static PlatformSettingsDto From(
        PlatformSettings settings,
        IImageUrlComposer imageUrlComposer,
        IReadOnlyDictionary<Guid, string> modifierNames) => new()
    {
        PlatformName = settings.PlatformName,
        LogoUrl = imageUrlComposer.Compose(settings.LogoUrl),
        LogoUrlDark = imageUrlComposer.Compose(settings.LogoUrlDark),
        FaviconUrl = imageUrlComposer.Compose(settings.FaviconUrl),
        Theme = PlatformThemeDto.From(settings.Theme),
        LogoHeightPx = settings.LogoHeight?.Px,
        Fonts = PlatformFontsDto.From(settings, imageUrlComposer),
        HiddenLanguages = settings.HiddenLanguages.Codes,
        LoginPanelShown = settings.LoginPanelShown,
        ModifiedAt = settings.ModifiedAt,
        ModifiedBy = settings.ModifiedBy,
        ModifiedByName = settings.ModifiedBy.HasValue
            ? modifierNames.GetValueOrDefault(settings.ModifiedBy.Value)
            : null
    };
}

/// <summary>
/// Minimal branding payload served anonymously to render the platform
/// name/logo on pre-auth screens (login, invitations) and the browser tab.
/// </summary>
public class PlatformBrandingDto
{
    public string PlatformName { get; set; } = string.Empty;
    public string? LogoUrl { get; set; }
    public string? LogoUrlDark { get; set; }
    public string? FaviconUrl { get; set; }

    /// <summary>
    /// The height in pixels the logo is shown at on the sign-in pages, or null while none is
    /// chosen: the page then uses <see cref="LogoHeights.PlatformDefaultPx"/>.
    /// </summary>
    public int? LogoHeightPx { get; set; }

    /// <summary>
    /// The platform appearance, rendered by both apps for every visitor.
    /// </summary>
    public PlatformThemeDto Theme { get; set; } = PlatformThemeDto.From(PlatformTheme.Default);

    /// <summary>
    /// The platform's own fonts, used by both apps and by every sign-in page design; each
    /// absent while the shipped IBM Plex Sans is used.
    /// </summary>
    public PlatformFontsDto Fonts { get; set; } = new();

    /// <summary>
    /// The language codes both apps leave out of their language menus and never download; a
    /// page that would open in one opens in English. Empty when every language is shown.
    /// </summary>
    public IReadOnlyList<string> HiddenLanguages { get; set; } = [];

    /// <summary>
    /// Whether the sign-in pages have the panel beside the form. False: the platform's pages have
    /// none, nor has an application's page whose <c>LoginDesign</c> is null (no active design of
    /// its own; the platform's is never offered in its place while the panel is hidden).
    /// </summary>
    public bool LoginPanelShown { get; set; } = true;

    /// <summary>
    /// Whether the sign-in page offers the "Stay signed in" box: true only while
    /// the person decides (<c>IdentityProvider:StaySignedInMode</c> =
    /// <c>PersonChooses</c>). Only this boolean is published, never the mode: the
    /// page acts on nothing else, and the server applies the setting to every
    /// sign-in whatever the page sends (OI-165).
    /// </summary>
    public bool StaySignedInOffered { get; set; } = true;

    /// <summary>
    /// Whether the sign-in page offers a code sent by email (OI-215): true while email
    /// sending is on. A hint for the page, which the browser caches with the rest of
    /// this answer: the server decides every request on its own settings.
    /// </summary>
    public bool CodeSignInOffered { get; set; } = true;

    /// <summary>
    /// Whether passkeys may run on the sign-in page (OI-280): true while <c>Passkeys:Enabled</c>
    /// is on, the process started with an RP ID, and every listed first-party origin is one that
    /// RP ID covers (at least one listed). That is the settings part of the passkey routes' own
    /// check (REVIEW 159 F3, refining D6); the schema and another RP ID's live passkeys need the
    /// database and stay the gate's. The page asks after the address whether it has a passkey
    /// only while this is true, and shapes its first screen by it at first paint. A hint like
    /// <see cref="CodeSignInOffered"/>, which the browser caches with the rest of this answer: the
    /// passkey routes' 404 gate stays the authority, and a page that was told true while passkeys
    /// do not run spends one round trip, then goes on as before.
    /// </summary>
    public bool PasskeySignInOffered { get; set; }

    /// <summary>
    /// Which method the sign-in page puts first (OI-215, D-215-6 (a)): <c>code</c> when a
    /// new account signs up without a password, otherwise <c>password</c>. The other
    /// method stays a visible link.
    /// </summary>
    public string PrimaryMethod { get; set; } = SignInMethods.Password;

    /// <summary>Whether a visitor may create an account (<c>Registration:AllowSelfRegistration</c>).</summary>
    public bool SelfRegistrationOpen { get; set; } = true;

    /// <summary>
    /// Whether a sign-up asks for a password (OI-215): the switch, honoured only while
    /// email is on.
    /// </summary>
    public bool PasswordAtSignUp { get; set; } = true;

    /// <summary>Whether a sign-up asks for a first and last name (OI-215).</summary>
    public bool NameAtSignUp { get; set; } = true;

    /// <summary>
    /// The design the platform's own sign-in pages show in their panel, or null for the plain
    /// panel. The page fetches the rendered design only when this is present, and keys its copy
    /// on <c>ContentHash</c>.
    /// </summary>
    public LoginDesignRefDto? LoginDesign { get; set; }

    /// <summary>
    /// Whether the sign-in pages carry DB-IP's attribution under the privacy policy link: true
    /// exactly while a folder for the IP data is set (<c>Risk:DataDirectory</c>), the only state
    /// in which the server looks addresses up in DB-IP's data, and so the only one in which its
    /// licence (CC BY 4.0) asks for the link. With no folder nothing is loaded or used, and the
    /// pages show nothing.
    /// </summary>
    public bool IpDataAttributionShown { get; set; }
}

/// <summary>
/// The platform's own fonts by role.
/// </summary>
public class PlatformFontsDto
{
    /// <summary>The heading font, or null while titles use the body font.</summary>
    public PlatformFontDto? Heading { get; set; }

    /// <summary>The body font, or null while the shipped IBM Plex Sans is used.</summary>
    public PlatformFontDto? Body { get; set; }

    /// <summary>The fonts of <paramref name="settings"/>, with their files' public URLs.</summary>
    public static PlatformFontsDto From(PlatformSettings settings, IImageUrlComposer urlComposer) => new()
    {
        Heading = PlatformFontDto.FromOrNull(settings.FontFor(FontRole.Heading), urlComposer),
        Body = PlatformFontDto.FromOrNull(settings.FontFor(FontRole.Body), urlComposer),
    };
}

/// <summary>
/// One platform font: a WOFF2 file, served with <c>Access-Control-Allow-Origin: *</c> so any
/// page (and the sandboxed design frame) can load it.
/// </summary>
public class PlatformFontDto
{
    /// <summary>The public URL of the WOFF2 file; it changes whenever the file does.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// The family name the file declares, for the console to show; null when it declares none.
    /// Pages never use it in CSS: they register the file under a family name of their own.
    /// </summary>
    public string? FamilyName { get; set; }

    public static PlatformFontDto? FromOrNull(PlatformFont? font, IImageUrlComposer urlComposer) =>
        font is null
            ? null
            : new PlatformFontDto { Url = urlComposer.Compose(font.Key)!, FamilyName = font.FamilyName };
}

/// <summary>
/// The wire names of the two sign-in methods the sign-in page offers (OI-215).
/// </summary>
public static class SignInMethods
{
    /// <summary>The address and the password.</summary>
    public const string Password = "password";

    /// <summary>A code emailed to the address.</summary>
    public const string Code = "code";
}

/// <summary>
/// The platform appearance as shadcn/ui's theme builder describes it. Values
/// are registry names (<see cref="ThemePresets"/>); a colour choice of
/// <c>"custom"</c> carries a <c>#rrggbb</c> colour per mode instead.
/// </summary>
public class PlatformThemeDto
{
    public ThemeColorChoiceDto Base { get; set; } = new();
    public ThemeColorChoiceDto Theme { get; set; } = new();
    public ThemeColorChoiceDto Chart { get; set; } = new();
    public string Radius { get; set; } = ThemePresets.DefaultRadius;
    public string MenuAccent { get; set; } = ThemePresets.DefaultMenuAccent;

    /// <summary>The height of every control (buttons, inputs, selects, toggles…).</summary>
    public ThemeSizeChoiceDto ControlSize { get; set; } = ThemeSizeChoiceDto.From(ThemeSizeChoice.Default);

    /// <summary>The height of a table row holding one line of text.</summary>
    public ThemeSizeChoiceDto TableRowHeight { get; set; } = ThemeSizeChoiceDto.From(ThemeSizeChoice.Default);

    /// <summary>
    /// The size of the header's icon buttons and avatar: <c>small</c> or <c>default</c>.
    /// The platform's only; an application's appearance always reads the default.
    /// </summary>
    public string HeaderIconSize { get; set; } = ThemePresets.DefaultHeaderIconSize;

    /// <summary>The colour of cards, custom with both modes; null while they follow the base colour.</summary>
    public ThemeColorChoiceDto? Card { get; set; }

    /// <summary>
    /// The colour of the border of cards and of the tables' frame, custom with both modes; null
    /// while it is automatic.
    /// </summary>
    public ThemeColorChoiceDto? CardBorder { get; set; }

    /// <summary>
    /// The colour of the side menu, custom with both modes; null while it follows the base
    /// colour. The platform's only: an application's pages have no side menu.
    /// </summary>
    public ThemeColorChoiceDto? Sidebar { get; set; }

    /// <summary>
    /// The colour of the side menu's selected item, custom with both modes; null while it is the
    /// menu's hover colour. The platform's only.
    /// </summary>
    public ThemeColorChoiceDto? SidebarActive { get; set; }

    /// <summary>The control height on a tablet; null while it follows the computer's.</summary>
    public ThemeSizeChoiceDto? ControlSizeTablet { get; set; }

    /// <summary>The control height on a phone; null while it follows the computer's.</summary>
    public ThemeSizeChoiceDto? ControlSizePhone { get; set; }

    /// <summary>The table row height on a tablet; null while it follows the computer's, raised to the tablet's controls.</summary>
    public ThemeSizeChoiceDto? TableRowHeightTablet { get; set; }

    /// <summary>The table row height on a phone; null while it follows the computer's, raised to the phone's controls.</summary>
    public ThemeSizeChoiceDto? TableRowHeightPhone { get; set; }

    public static PlatformThemeDto From(PlatformTheme theme) => new()
    {
        Base = ThemeColorChoiceDto.From(theme.Base),
        Theme = ThemeColorChoiceDto.From(theme.Theme),
        Chart = ThemeColorChoiceDto.From(theme.Chart),
        Radius = theme.Radius,
        MenuAccent = theme.MenuAccent,
        ControlSize = ThemeSizeChoiceDto.From(theme.ControlSize),
        TableRowHeight = ThemeSizeChoiceDto.From(theme.TableRowHeight),
        HeaderIconSize = theme.HeaderIconSize,
        Card = ThemeColorChoiceDto.FromOrNull(theme.Optional.Card),
        CardBorder = ThemeColorChoiceDto.FromOrNull(theme.Optional.CardBorder),
        Sidebar = ThemeColorChoiceDto.FromOrNull(theme.Optional.Sidebar),
        SidebarActive = ThemeColorChoiceDto.FromOrNull(theme.Optional.SidebarActive),
        ControlSizeTablet = ThemeSizeChoiceDto.FromOrNull(theme.Optional.ControlSizeTablet),
        ControlSizePhone = ThemeSizeChoiceDto.FromOrNull(theme.Optional.ControlSizePhone),
        TableRowHeightTablet = ThemeSizeChoiceDto.FromOrNull(theme.Optional.TableRowHeightTablet),
        TableRowHeightPhone = ThemeSizeChoiceDto.FromOrNull(theme.Optional.TableRowHeightPhone),
    };

    /// <summary>The DTO of an appearance that may be absent (an application's own).</summary>
    public static PlatformThemeDto? FromOrNull(PlatformTheme? theme) => theme is null ? null : From(theme);
}

/// <summary>
/// One size choice of the platform appearance.
/// </summary>
public class ThemeSizeChoiceDto
{
    /// <summary>A size step (<c>compact</c>, <c>default</c>, <c>comfortable</c>), or <c>"custom"</c>.</summary>
    public string Preset { get; set; } = ThemePresets.DefaultSize;

    /// <summary>The height in pixels of a custom choice; otherwise absent.</summary>
    public int? Px { get; set; }

    public static ThemeSizeChoiceDto From(ThemeSizeChoice choice) => new()
    {
        Preset = choice.Preset,
        Px = choice.Px,
    };

    /// <summary>The DTO of a choice that may be unmade.</summary>
    public static ThemeSizeChoiceDto? FromOrNull(ThemeSizeChoice? choice) => choice is null ? null : From(choice);
}

/// <summary>
/// One colour choice of the platform appearance.
/// </summary>
public class ThemeColorChoiceDto
{
    /// <summary>A registry name, or <c>"custom"</c>.</summary>
    public string Preset { get; set; } = string.Empty;

    /// <summary>The light-mode <c>#rrggbb</c> colour of a custom choice; otherwise absent.</summary>
    public string? Light { get; set; }

    /// <summary>The dark-mode <c>#rrggbb</c> colour of a custom choice; otherwise absent.</summary>
    public string? Dark { get; set; }

    public static ThemeColorChoiceDto From(ThemeColorChoice choice) => new()
    {
        Preset = choice.Preset,
        Light = choice.Light,
        Dark = choice.Dark,
    };

    /// <summary>The DTO of a choice that may be unmade.</summary>
    public static ThemeColorChoiceDto? FromOrNull(ThemeColorChoice? choice) => choice is null ? null : From(choice);
}
