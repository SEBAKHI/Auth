using Auth.Domain.Enums;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.CreatePasswordlessUser;

/// <summary>
/// Adds one account with no password, for the welcome message: the person signs in with a code sent
/// to the address. Sent only by <see cref="CreateUsers.CreateUsersWithWelcomeCommandHandler"/>, never
/// bound from a request. A missing name stays empty, for the person to fill in.
/// </summary>
public sealed record CreatePasswordlessUserCommand(
    string Email,
    string? FirstName,
    string? LastName,
    string? PhoneNumber,
    string? PreferredLanguage,
    string? TimeZone,
    AccountType AccountType) : IRequest<ErrorOr<Guid>>
{
    /// <summary>The administrator adding it.</summary>
    public Guid CreatedBy { get; init; }
}
