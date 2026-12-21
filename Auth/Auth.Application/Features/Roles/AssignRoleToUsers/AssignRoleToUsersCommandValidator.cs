using Auth.Application.Validators.Rules;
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
    }
}
