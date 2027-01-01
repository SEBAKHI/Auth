using Auth.Application.Validators.Rules;
using Auth.Domain.Errors;
using FluentValidation;

namespace Auth.Application.Features.Applications.CreateApplication;

/// <summary>
/// Validates the CreateApplicationCommand input fields.
/// </summary>
public class CreateApplicationCommandValidator : AbstractValidator<CreateApplicationCommand>
{
    /// <summary>The <c>Applications.Code</c> column's size: half of a role's code, so it has its own sentence too.</summary>
    private const int CodeMaxLength = 50;

    public CreateApplicationCommandValidator()
    {
        RuleFor(x => x.Code)
            .NotEmpty().WithErrorCode(CodeErrors.Required.Code)
            .MaximumLength(CodeMaxLength).WithErrorCode(ApplicationErrors.CodeTooLong.Code)
            .Matches(SharedValidationRules.CodePattern).WithErrorCode(CodeErrors.InvalidFormat.Code);
        RuleFor(x => x.Name).IsValidName();
        RuleFor(x => x.Description).IsValidDescription().When(x => x.Description is not null);
        // Both URL columns are NVARCHAR(500); the old 2048 ceiling let longer values through to a failed INSERT.
        RuleFor(x => x.BaseUrl)
            .MaximumLength(500).WithErrorCode(ApplicationErrors.BaseUrlTooLong.Code)
            .When(x => x.BaseUrl is not null);
        RuleFor(x => x.LogoUrl)
            .MaximumLength(500).WithErrorCode(ApplicationErrors.LogoUrlTooLong.Code)
            .When(x => x.LogoUrl is not null);
        RuleFor(x => x.LogoUrlDark)
            .MaximumLength(500).WithErrorCode(ApplicationErrors.LogoUrlDarkTooLong.Code)
            .When(x => x.LogoUrlDark is not null);
        RuleFor(x => x.FaviconUrl)
            .MaximumLength(500).WithErrorCode(ApplicationErrors.FaviconUrlTooLong.Code)
            .When(x => x.FaviconUrl is not null);
        RuleFor(x => x.InitiateLoginUri!)
            .IsValidInitiateLoginUri()
            .When(x => !string.IsNullOrWhiteSpace(x.InitiateLoginUri));
        RuleFor(x => x.BackchannelLogoutUri!)
            .IsValidBackchannelLogoutUri()
            .When(x => !string.IsNullOrWhiteSpace(x.BackchannelLogoutUri));
        RuleFor(x => x.ResourceUri!)
            .IsValidResourceUri()
            .When(x => !string.IsNullOrWhiteSpace(x.ResourceUri));
        RuleFor(x => x.ContactEmail!).IsValidContactEmail().When(x => x.ContactEmail is not null);
        RuleFor(x => x.SessionTimeoutMinutes).GreaterThan(0).WithErrorCode(ApplicationErrors.SessionTimeoutNotPositive.Code);
        RuleFor(x => x.MaxConcurrentSessions).GreaterThan(0).WithErrorCode(ApplicationErrors.MaxConcurrentSessionsNotPositive.Code);
        RuleFor(x => x.ReauthenticationMaxAgeMinutes).IsValidReauthenticationMaxAge();
        RuleFor(x => x.AccessMode).IsInEnum().WithErrorCode(ApplicationErrors.AccessModeInvalid.Code);

        // Same allowlist rules as the update path: a redirect URI registered at
        // creation is exactly as much of a security boundary as one added later.
        RuleFor(x => x.RedirectUris!)
            .IsWithinRedirectUriLimit()
            .When(x => x.RedirectUris is not null);

        RuleForEach(x => x.RedirectUris!)
            .IsValidRedirectUri()
            .When(x => x.RedirectUris is not null);

        RuleFor(x => x.PostLogoutRedirectUris!)
            .IsWithinPostLogoutRedirectUriLimit()
            .When(x => x.PostLogoutRedirectUris is not null);

        RuleForEach(x => x.PostLogoutRedirectUris!)
            .IsValidPostLogoutRedirectUri()
            .When(x => x.PostLogoutRedirectUris is not null);

        RuleFor(x => x.ConfidentialRedirectUris!)
            .IsWithinConfidentialRedirectUriLimit()
            .When(x => x.ConfidentialRedirectUris is not null);

        RuleForEach(x => x.ConfidentialRedirectUris!)
            .IsValidConfidentialRedirectUri()
            .When(x => x.ConfidentialRedirectUris is not null);

        RuleFor(x => x.AllowedScopes!)
            .IsValidAllowedScopes()
            .When(x => x.AllowedScopes is not null);
    }
}
