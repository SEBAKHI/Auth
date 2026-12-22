using Auth.Application.Validators.Rules;
using Auth.Domain.Errors;
using FluentValidation;

namespace Auth.Application.Features.Users.CreatePasswordlessUser;

/// <summary>
/// The rules of the form for one person, but the name: here it may be missing.
/// </summary>
public class CreatePasswordlessUserCommandValidator : AbstractValidator<CreatePasswordlessUserCommand>
{
    public CreatePasswordlessUserCommandValidator()
    {
        RuleFor(x => x.Email).IsValidEmail();
        RuleFor(x => x.FirstName!).IsValidFirstName().When(x => !string.IsNullOrEmpty(x.FirstName));
        RuleFor(x => x.LastName!).IsValidLastName().When(x => !string.IsNullOrEmpty(x.LastName));
        RuleFor(x => x.PhoneNumber).IsValidPhoneNumber().When(x => x.PhoneNumber is not null);
        RuleFor(x => x.PreferredLanguage).IsValidPreferredLanguage().When(x => x.PreferredLanguage is not null);
        RuleFor(x => x.TimeZone).IsValidTimeZone(UserErrors.TimeZoneInvalid).When(x => x.TimeZone is not null);
        RuleFor(x => x.AccountType).IsInEnum().WithErrorCode(UserErrors.AccountTypeInvalid.Code);
    }
}
