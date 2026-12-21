using Auth.Application.Validators.Rules;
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
    }
}
