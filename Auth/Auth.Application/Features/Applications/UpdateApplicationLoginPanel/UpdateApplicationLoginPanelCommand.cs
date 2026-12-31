using Auth.Application.DTOs;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Applications.UpdateApplicationLoginPanel;

/// <summary>
/// Shows or hides the panel beside the sign-in form of an application's pages, and chooses
/// whether the platform's logo stands on them while it is hidden. No design is touched.
/// </summary>
/// <remarks>
/// Not a field on the update contract, for the reason given at <c>SetApplicationActiveCommand</c>:
/// the console's update is a full-object PUT built from possibly stale client state.
/// </remarks>
/// <param name="ApplicationId">The application.</param>
/// <param name="Shown">Whether its pages have the panel.</param>
/// <param name="PlatformLogoShown">
/// Whether the platform's logo stands on its pages while they have no panel. Kept, and without
/// effect, while <paramref name="Shown"/> is true.
/// </param>
public sealed record UpdateApplicationLoginPanelCommand(
    Guid ApplicationId,
    bool Shown,
    bool PlatformLogoShown) : IRequest<ErrorOr<ApplicationLoginPanelDto>>
{
    /// <summary>The administrator saving it.</summary>
    public Guid ChangedBy { get; init; }
}
