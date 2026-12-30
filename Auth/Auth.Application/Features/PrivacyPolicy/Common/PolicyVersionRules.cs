using Auth.Domain.Errors;
using FluentValidation;

namespace Auth.Application.Features.PrivacyPolicy.Common;

/// <summary>
/// The rules of a policy version's fields, once for the command that records a version and the one that changes it.
/// </summary>
internal static class PolicyVersionRules
{
    /// <summary>The form of a version's name: "YYYY.MM".</summary>
    public static IRuleBuilderOptions<T, string?> IsPolicyVersionName<T>(this IRuleBuilder<T, string?> ruleBuilder) =>
        ruleBuilder.Matches(@"^\d{4}\.\d{2}\z").WithErrorCode(PrivacyPolicyErrors.VersionInvalidFormat.Code);

    /// <summary>The optional note on what changed; the column is NVARCHAR(1000).</summary>
    public static IRuleBuilderOptions<T, string?> IsValidPolicyChangeNote<T>(this IRuleBuilder<T, string?> ruleBuilder) =>
        ruleBuilder.MaximumLength(1000).WithErrorCode(PrivacyPolicyErrors.ChangeNoteTooLong.Code);
}
