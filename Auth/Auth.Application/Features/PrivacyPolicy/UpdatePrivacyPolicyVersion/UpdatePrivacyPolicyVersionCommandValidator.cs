using Auth.Application.Features.PrivacyPolicy.Common;
using FluentValidation;

namespace Auth.Application.Features.PrivacyPolicy.UpdatePrivacyPolicyVersion;

/// <summary>
/// Validates the UpdatePrivacyPolicyVersionCommand input fields.
/// </summary>
public class UpdatePrivacyPolicyVersionCommandValidator
    : AbstractValidator<UpdatePrivacyPolicyVersionCommand>
{
    public UpdatePrivacyPolicyVersionCommandValidator()
    {
        // A new name only: the console sends the name with every save, and a version keeps the one it has.
        RuleFor(x => x.NewVersion)
            .IsPolicyVersionName()
            .When(x => !string.IsNullOrWhiteSpace(x.NewVersion) && x.NewVersion != x.Version);

        RuleFor(x => x.ChangeNote).IsValidPolicyChangeNote();
    }
}
