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
/// the console's update is a full-object PUT built from possibly stale client state. For the same
/// reason each value may be left out: a caller names only what it changes, and cannot put back
/// what somebody else changed in the other.
/// </remarks>
/// <param name="ApplicationId">The application.</param>
/// <param name="Shown">Whether its pages have the panel; null leaves it as it is.</param>
/// <param name="PlatformLogoShown">
/// Whether the platform's logo stands on its pages while they have no panel; null leaves it as it
/// is. Kept, and without effect, while the panel is shown.
/// </param>
public sealed record UpdateApplicationLoginPanelCommand(
    Guid ApplicationId,
    bool? Shown,
    bool? PlatformLogoShown) : IRequest<ErrorOr<ApplicationLoginPanelDto>>
{
    /// <summary>The administrator saving it.</summary>
    public Guid ChangedBy { get; init; }
}
