using Auth.Application.Common.Argon2id;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Security;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.CompleteRegistration;

/// <summary>
/// The third step of a verify-first self-registration: the code again, and
/// now the password and the name. This is the step that creates the account
/// and consumes the code. There is deliberately no address in it: the handle
/// fixes the address, which is what makes it uneditable on the screen and
/// unforgeable on the wire. No phone number either — it is written on another
/// connection after the account row exists, which cannot see the row inside
/// this step's transaction; it returns as a profile edit after sign-in.
/// </summary>
/// <param name="PendingId">The handle the start step answered with.</param>
/// <param name="Otp">The code that reached the address, presented once more.</param>
/// <param name="Password">
/// The new account's password. Optional while <c>Registration:PasswordAtSignUp</c> is
/// off and email is on (OI-215): without one the account signs in by emailed code.
/// </param>
/// <param name="FirstName">The new account's first name; optional while <c>Registration:NameAtSignUp</c> is off.</param>
/// <param name="LastName">The new account's last name; optional likewise.</param>
/// <param name="TimeZone">IANA time zone, or null for UTC.</param>
/// <param name="CreateOrganization">Whether to create the personal organization; off by default.</param>
/// <param name="StaySignedIn">The person's "Stay signed in" choice on the sign-in page (OI-359); false from a page with no box.</param>
/// <param name="DeviceId">The calling browser's own identifier, for the session.</param>
/// <param name="IpAddress">The caller's address as the gateway forwarded it.</param>
/// <param name="UserAgent">The caller's user agent.</param>
public record CompleteRegistrationCommand(
    string PendingId,
    string Otp,
    string? Password,
    string? FirstName,
    string? LastName,
    string? TimeZone,
    bool CreateOrganization,
    bool StaySignedIn,
    string? DeviceId,
    string? IpAddress,
    string? UserAgent) : IRequest<ErrorOr<LoginResponse>>, IArgon2idWork, ICandidatePasswordRequest
{
    // The password the handler checks: none when the sign-up sent none.
    string? ICandidatePasswordRequest.CandidatePassword => SignUpRequirements.Sent(Password) ? Password : null;
}
