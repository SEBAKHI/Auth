using Auth.Application.Validators.Rules;
using Auth.Domain.Errors;
using FluentValidation;

namespace Auth.Application.Features.Permissions.GrantPermissionToUsers;

/// <summary>
/// Validates the GrantPermissionToUsersCommand input fields.
/// </summary>
public class GrantPermissionToUsersCommandValidator : AbstractValidator<GrantPermissionToUsersCommand>
{
    public GrantPermissionToUsersCommandValidator()
    {
        RuleFor(x => x.UserIds).IsValidBulkSelection();
        RuleFor(x => x.ExpiresAt!.Value)
            .GreaterThan(_ => DateTime.UtcNow).WithErrorCode(ExpiryErrors.NotInFuture.Code)
            .When(x => x.ExpiresAt.HasValue)
            // The property is ExpiresAt; without this the path would read "ExpiresAt.Value".
            .OverridePropertyName(nameof(GrantPermissionToUsersCommand.ExpiresAt));
    }
}
