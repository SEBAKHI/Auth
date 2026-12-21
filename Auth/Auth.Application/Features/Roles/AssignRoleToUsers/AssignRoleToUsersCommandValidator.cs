using Auth.Application.Validators.Rules;
using Auth.Domain.Errors;
using FluentValidation;

namespace Auth.Application.Features.Roles.AssignRoleToUsers;

/// <summary>
/// Validates the AssignRoleToUsersCommand input fields.
/// </summary>
public class AssignRoleToUsersCommandValidator : AbstractValidator<AssignRoleToUsersCommand>
{
    public AssignRoleToUsersCommandValidator()
    {
        RuleFor(x => x.UserIds).IsValidBulkSelection();
        RuleFor(x => x.ExpiresAt!.Value)
            .GreaterThan(_ => DateTime.UtcNow).WithErrorCode(ExpiryErrors.NotInFuture.Code)
            .When(x => x.ExpiresAt.HasValue)
            // The property is ExpiresAt; without this the path would read "ExpiresAt.Value".
            .OverridePropertyName(nameof(AssignRoleToUsersCommand.ExpiresAt));
    }
}
