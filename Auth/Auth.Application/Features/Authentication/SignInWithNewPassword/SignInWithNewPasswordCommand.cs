using Auth.Application.Common.Argon2id;
using Auth.Application.DTOs;
using Auth.Application.Security;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.SignInWithNewPassword;

/// <summary>
/// Chooses the new password a sign-in was held for, and completes that sign-in (OI-318).
/// </summary>
/// <param name="Ticket">The ticket the held sign-in answered with.</param>
/// <param name="NewPassword">The password the person chose.</param>
/// <param name="ConfirmNewPassword">
/// The new password typed a second time, which must equal <paramref name="NewPassword"/>.
/// Null when the caller carries no confirmation.
/// </param>
/// <param name="DeviceId">The calling browser's own identifier, for the session.</param>
/// <param name="IpAddress">The caller's address as the gateway forwarded it.</param>
/// <param name="UserAgent">The caller's user agent.</param>
public record SignInWithNewPasswordCommand(
    string Ticket,
    string NewPassword,
    string? ConfirmNewPassword,
    string? DeviceId,
    string? IpAddress,
    string? UserAgent) : IRequest<ErrorOr<LoginResponse>>, IArgon2idWork, ICandidatePasswordRequest
{
    string? ICandidatePasswordRequest.CandidatePassword => NewPassword;
}
