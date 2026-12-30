using Auth.Application.Features.PrivacyPolicy.Common;
using Auth.Domain.Errors;
using FluentValidation;

namespace Auth.Application.Features.PrivacyPolicy.CreatePrivacyPolicyVersion;

/// <summary>
/// Validates the CreatePrivacyPolicyVersionCommand input fields.
/// </summary>
public class CreatePrivacyPolicyVersionCommandValidator
    : AbstractValidator<CreatePrivacyPolicyVersionCommand>
{
    public CreatePrivacyPolicyVersionCommandValidator()
    {
        RuleFor(x => x.Version)
            .NotEmpty().WithErrorCode(PrivacyPolicyErrors.VersionRequired.Code)
            .IsPolicyVersionName();

        RuleFor(x => x.ChangeNote).IsValidPolicyChangeNote();
    }
}
