using Auth.Domain.Errors;
using FluentValidation;

namespace Auth.Application.Features.Applications.UpdateApplicationLoginPanel;

/// <summary>
/// Validates the shape of <see cref="UpdateApplicationLoginPanelCommand"/>.
/// </summary>
public class UpdateApplicationLoginPanelCommandValidator : AbstractValidator<UpdateApplicationLoginPanelCommand>
{
    public UpdateApplicationLoginPanelCommandValidator()
    {
        RuleFor(x => x.ApplicationId).NotEmpty().WithErrorCode(ApplicationErrors.IdRequired.Code);
    }
}
