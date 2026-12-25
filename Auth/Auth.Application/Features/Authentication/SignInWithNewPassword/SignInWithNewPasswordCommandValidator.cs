using Auth.Application.Validators.Rules;
using Auth.Domain.Constants;
using Auth.Domain.Errors;
using FluentValidation;

namespace Auth.Application.Features.Authentication.SignInWithNewPassword;

/// <summary>
/// Validates the SignInWithNewPasswordCommand input fields. A missing ticket is answered as one that has ended.
/// </summary>
public class SignInWithNewPasswordCommandValidator : AbstractValidator<SignInWithNewPasswordCommand>
{
    public SignInWithNewPasswordCommandValidator()
    {
        RuleFor(x => x.Ticket).IsRequiredToken(AuthErrors.SessionExpired);

        RuleFor(x => x.NewPassword)
            .NotEmpty().WithErrorCode(PasswordErrors.NewRequired.Code)
            .MaximumLength(PasswordLimits.MaxLength).WithErrorCode(PasswordErrors.NewTooLong.Code);

        RuleFor(x => x.ConfirmNewPassword)
            .Equal(x => x.NewPassword).WithErrorCode(PasswordErrors.ConfirmationMismatch.Code)
            .When(x => x.ConfirmNewPassword is not null);
    }
}
