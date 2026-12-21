using Auth.Domain.Errors;
using FluentValidation;

namespace Auth.Application.Features.Users.SetAccountType;

/// <summary>
/// Validates the SetAccountTypeCommand input fields.
/// </summary>
public class SetAccountTypeCommandValidator : AbstractValidator<SetAccountTypeCommand>
{
    public SetAccountTypeCommandValidator()
    {
        RuleFor(x => x.AccountType).IsInEnum().WithErrorCode(UserErrors.AccountTypeInvalid.Code);
    }
}
