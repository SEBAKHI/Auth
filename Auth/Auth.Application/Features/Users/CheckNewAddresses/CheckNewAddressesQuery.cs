using Auth.Application.Features.Users.CreateUsers;
using Auth.Domain.Errors;
using ErrorOr;
using FluentValidation;
using MediatR;

namespace Auth.Application.Features.Users.CheckNewAddresses;

/// <summary>
/// The addresses a batch is about to add, checked before anything is saved: which are free, which an
/// account holds already, and which are not addresses. Reads only. A destroyed account's address
/// answers as taken, as the form for one person does.
/// </summary>
public sealed record CheckNewAddressesQuery(IReadOnlyList<string> Emails) : IRequest<ErrorOr<IReadOnlyList<AddressCheck>>>;

/// <summary>What one address is to a new account.</summary>
public enum AddressState
{
    Available = 1,
    Taken = 2,
    Invalid = 3
}

/// <summary>One address, as it was sent, and what it is.</summary>
public sealed record AddressCheck(string Email, AddressState State);

/// <summary>As many addresses as the welcome message takes.</summary>
public class CheckNewAddressesQueryValidator : AbstractValidator<CheckNewAddressesQuery>
{
    public CheckNewAddressesQueryValidator()
    {
        RuleFor(x => x.Emails)
            .Must(emails => emails is { Count: >= 1 and <= CreateUsersWithWelcomeCommand.MostPeople })
            .WithErrorCode(UserErrors.BulkCreationOutOfRange.Code);
    }
}
