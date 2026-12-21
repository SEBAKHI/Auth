using Auth.Application.Common.Argon2id;
using Auth.Application.DTOs;
using Auth.Application.Security;
using Auth.Domain.Enums;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.CreateUser;

/// <summary>
/// Command to create a new user. <see cref="RequirePasswordChange"/> asks the new
/// owner to replace the administrator's password at the first sign-in.
/// </summary>
public record CreateUserCommand(
    string Email,
    string Password,
    string FirstName,
    string LastName,
    string? PhoneNumber = null,
    string? PreferredLanguage = null,
    string? TimeZone = null,
    string? Theme = null,
    bool RequirePasswordChange = false,
    AccountType AccountType = AccountType.Team) : IRequest<ErrorOr<UserDto>>, IArgon2idWork, ICandidatePasswordRequest
{
    string? ICandidatePasswordRequest.CandidatePassword => Password;

    /// <summary>
    /// The ID of the user creating this account (for audit).
    /// </summary>
    public Guid CreatedBy { get; init; }
}
