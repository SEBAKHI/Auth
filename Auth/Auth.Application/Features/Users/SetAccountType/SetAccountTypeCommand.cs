using Auth.Domain.Enums;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.SetAccountType;

/// <summary>
/// Moves an account between the team and the people who use the applications.
/// </summary>
/// <param name="UserId">The account to move.</param>
/// <param name="AccountType">Where to.</param>
/// <param name="ChangedBy">The administrator moving it.</param>
public record SetAccountTypeCommand(
    Guid UserId,
    AccountType AccountType,
    Guid ChangedBy) : IRequest<ErrorOr<Success>>;
