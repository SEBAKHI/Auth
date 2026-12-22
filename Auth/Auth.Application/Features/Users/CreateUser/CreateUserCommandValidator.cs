using Auth.Application.Validators.Rules;
using Auth.Domain.Errors;
using Auth.Application.Features.Users.Common;
using FluentValidation;

namespace Auth.Application.Features.Users.CreateUser;

/// <summary>
/// Validates the CreateUserCommand input fields.
/// </summary>
public class CreateUserCommandValidator : AbstractValidator<CreateUserCommand>
{
    public CreateUserCommandValidator()
    {
        Include(new NewAccountFieldsValidator());
        RuleFor(x => x.Theme).IsValidTheme().When(x => x.Theme is not null);
    }
}
