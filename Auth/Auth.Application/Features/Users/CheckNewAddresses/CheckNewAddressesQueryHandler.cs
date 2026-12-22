using Auth.Application.Features.Users.Common;
using Auth.Application.Validators.Rules;
using ErrorOr;
using FluentValidation;
using MediatR;

namespace Auth.Application.Features.Users.CheckNewAddresses;

/// <summary>
/// Checks each address by the rule the new account will meet, and the writer's own test of whether it
/// is free, so the answer here is the one saving would give.
/// </summary>
public class CheckNewAddressesQueryHandler : IRequestHandler<CheckNewAddressesQuery, ErrorOr<IReadOnlyList<AddressCheck>>>
{
    private static readonly InlineValidator<string> AddressRule = new() { v => v.RuleFor(email => email).IsValidEmail() };

    private readonly NewAccountWriter _writer;

    public CheckNewAddressesQueryHandler(NewAccountWriter writer)
    {
        _writer = writer;
    }

    public async Task<ErrorOr<IReadOnlyList<AddressCheck>>> Handle(
        CheckNewAddressesQuery request,
        CancellationToken cancellationToken)
    {
        var checks = new List<AddressCheck>(request.Emails.Count);
        foreach (var email in request.Emails)
        {
            var state = !AddressRule.Validate(email ?? string.Empty).IsValid
                ? AddressState.Invalid
                : (await _writer.EnsureAddressFreeAsync(email!, cancellationToken)).IsError
                    ? AddressState.Taken
                    : AddressState.Available;
            checks.Add(new AddressCheck(email ?? string.Empty, state));
        }

        return checks;
    }
}
