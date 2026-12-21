using Auth.Application.DTOs;
using Auth.Application.Interfaces;
using Auth.Application.SystemSettings;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.SystemSettings.ResetSystemSettings;

/// <summary>
/// Removes every stored override of a section so all its fields fall back to
/// the configuration files.
/// </summary>
/// <param name="SectionKey">Registry section key.</param>
/// <param name="UpdatedBy">The administrator making the change.</param>
/// <param name="RequestOrigin">The browser Origin of the page making the change, if any (see UpdateSystemSettingsCommand).</param>
public record ResetSystemSettingsCommand(
    string SectionKey,
    Guid UpdatedBy,
    string? RequestOrigin = null) : IRequest<ErrorOr<SystemSettingsSectionDto>>, INeedsRecentSignIn
{
    /// <summary>
    /// The session the administrator's token belongs to: some sections change only after a recent
    /// proof of who they are.
    /// </summary>
    public Guid? ActorSessionId { get; init; }

    Guid INeedsRecentSignIn.ActorId => UpdatedBy;

    bool INeedsRecentSignIn.NeedsRecentSignIn => SystemSettingsRegistry.NeedsRecentSignIn(SectionKey);
}
