using Auth.Application.Common.Argon2id;
using Auth.Application.Security;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.ResetPassword;

/// <summary>
/// Command to reset a user's password using a reset token.
/// </summary>
/// <param name="Token">
/// The password reset token. Identifies the user on its own - the token is
/// hashed deterministically, so no email address is needed to look it up.
/// </param>
/// <param name="NewPassword">The new password to set.</param>
/// <param name="TerminateSessions">
/// Whether to terminate all sessions after password reset.
/// Null means use server configuration default.
/// </param>
/// <param name="ConfirmNewPassword">
/// The new password typed a second time, which must equal <paramref name="NewPassword"/>.
/// Null when the caller carries no confirmation.
/// </param>
public record ResetPasswordCommand(
    string Token,
    string NewPassword,
    bool? TerminateSessions = null,
    string? ConfirmNewPassword = null) : IRequest<ErrorOr<Success>>, IArgon2idWork, ICandidatePasswordRequest
{
    string? ICandidatePasswordRequest.CandidatePassword => NewPassword;
}
