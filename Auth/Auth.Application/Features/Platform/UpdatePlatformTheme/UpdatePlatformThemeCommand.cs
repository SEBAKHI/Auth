using Auth.Application.DTOs;
using Auth.Domain.ValueObjects;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Platform.UpdatePlatformTheme;

/// <summary>
/// Command to replace the platform appearance (base colour, theme, chart
/// colour, radius, menu accent, control height, table row height and header
/// icon size). The
/// branding — name, logos, favicon — is saved by
/// <c>UpdatePlatformSettingsCommand</c> and is not touched here.
/// </summary>
/// <param name="BaseColor">The base colour choice.</param>
/// <param name="Theme">The theme choice.</param>
/// <param name="Chart">The chart colour choice.</param>
/// <param name="Radius">The radius step.</param>
/// <param name="MenuAccent">The menu accent.</param>
/// <param name="ControlSize">The control height choice.</param>
/// <param name="TableRowHeight">The table row height choice.</param>
/// <param name="HeaderIconSize">The header icon size.</param>
/// <param name="UpdatedBy">ID of the admin performing the update.</param>
/// <param name="Optional">
/// The choices that may be left unmade (the colours of cards and of the side menu, the heights
/// of a tablet and a phone); null makes none of them.
/// </param>
public record UpdatePlatformThemeCommand(
    ThemeColorChoice? BaseColor,
    ThemeColorChoice? Theme,
    ThemeColorChoice? Chart,
    string? Radius,
    string? MenuAccent,
    ThemeSizeChoice? ControlSize,
    ThemeSizeChoice? TableRowHeight,
    string? HeaderIconSize,
    Guid UpdatedBy,
    ThemeOptionalChoices? Optional = null) : IRequest<ErrorOr<PlatformSettingsDto>>;
