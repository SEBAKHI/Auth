using Auth.Application.DTOs;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Applications.GetPublicBranding;

/// <summary>
/// Anonymous query for the minimal public branding of an application, shown on
/// the hosted login page during an authorize flow. Exposes nothing beyond the
/// display name, the logos and the tab icon, for an application a browser can sign in to its home
/// address, and its own appearance while that is switched on.
/// </summary>
/// <param name="ClientId">The application code acting as the public client id.</param>
public record GetPublicBrandingQuery(string ClientId) : IRequest<ErrorOr<PublicBrandingDto>>;

/// <summary>
/// Minimal public-facing application branding.
/// </summary>
public record PublicBrandingDto
{
    public required string Name { get; init; }
    public string? LogoUrl { get; init; }

    /// <summary>
    /// The dark-mode logo, or null when the application has one logo for both
    /// modes (clients fall back to <see cref="LogoUrl"/>).
    /// </summary>
    public string? LogoUrlDark { get; init; }

    /// <summary>
    /// The icon of the browser tab, or null when the application has none of its own. The page
    /// decides what stands in (the logo of the mode it is shown in, which only it knows).
    /// </summary>
    public string? FaviconUrl { get; init; }

    /// <summary>
    /// The height in pixels the logo is shown at above the sign-in form, or null while none is
    /// chosen: the page then uses <c>LogoHeights.ApplicationDefaultPx</c>. Light and dark logos
    /// share it.
    /// </summary>
    public int? LogoHeightPx { get; init; }

    /// <summary>
    /// Where the application is hosted (<c>Application.BaseUrl</c>), so a page that
    /// cannot send the visitor back through a sign-in request can still offer the
    /// way home (OI-145). Null unless the application has at least one registered
    /// redirect URI (one a browser can sign in to; D-68-1 (c)), and unless it is an
    /// absolute <c>https</c> URL, or <c>http</c> on a loopback host: the field is
    /// checked for length alone when it is saved, and a page renders it as a link.
    /// </summary>
    public string? HomeUrl { get; init; }

    /// <summary>
    /// The application's own appearance, present only while it is switched on; null means the
    /// platform's appearance applies. When present, the page shows it with the platform's in
    /// place of each choice that <see cref="ThemeOwnChoices"/> does not name.
    /// </summary>
    public PlatformThemeDto? Theme { get; init; }

    /// <summary>
    /// The names of the choices of <see cref="Theme"/> that are the application's own. Null:
    /// every choice is, and <see cref="Theme"/> replaces the platform's as a whole.
    /// </summary>
    public IReadOnlyList<string>? ThemeOwnChoices { get; init; }

    /// <summary>
    /// The design the application's sign-in pages show in their panel: its own active design,
    /// else the platform's, else null (the plain panel). The page fetches the rendered design
    /// only when this is present, and keys its copy on <c>ContentHash</c>. Always null while
    /// <see cref="LoginPanelShown"/> is false.
    /// </summary>
    public LoginDesignRefDto? LoginDesign { get; init; }

    /// <summary>
    /// Whether the application's sign-in pages have the panel beside the form. False: the form
    /// takes the whole page, whatever the platform's own switch says.
    /// </summary>
    public bool LoginPanelShown { get; init; } = true;

    /// <summary>
    /// Whether the platform's logo stands on those pages while <see cref="LoginPanelShown"/> is
    /// false; without effect otherwise, when the design makes that choice.
    /// </summary>
    public bool LoginPlatformLogoShown { get; init; } = true;
}
