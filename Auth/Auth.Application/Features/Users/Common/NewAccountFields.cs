using Auth.Application.Validators.Rules;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using FluentValidation;

namespace Auth.Application.Features.Users.Common;

/// <summary>What an administrator types for a new account with a password, by the form or the manual entry.</summary>
public interface INewAccountFields
{
    string? Email { get; }
    string? Password { get; }
    string? FirstName { get; }
    string? LastName { get; }
    string? PhoneNumber { get; }
    string? PreferredLanguage { get; }
    string? TimeZone { get; }
    AccountType AccountType { get; }
}

/// <summary>The rules those fields meet, whichever way they come.</summary>
public class NewAccountFieldsValidator : AbstractValidator<INewAccountFields>
{
    public NewAccountFieldsValidator()
    {
        RuleFor(x => x.Email!).IsValidEmail();
        RuleFor(x => x.Password!).IsRequiredPassword();
        RuleFor(x => x.FirstName!).IsValidFirstName();
        RuleFor(x => x.LastName!).IsValidLastName();
        RuleFor(x => x.PhoneNumber).IsValidPhoneNumber().When(x => x.PhoneNumber is not null);
        RuleFor(x => x.PreferredLanguage).IsValidPreferredLanguage().When(x => x.PreferredLanguage is not null);
        RuleFor(x => x.TimeZone).IsValidTimeZone(UserErrors.TimeZoneInvalid).When(x => x.TimeZone is not null);
        RuleFor(x => x.AccountType).IsInEnum().WithErrorCode(UserErrors.AccountTypeInvalid.Code);
    }
}
