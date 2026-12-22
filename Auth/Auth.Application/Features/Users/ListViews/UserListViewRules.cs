using Auth.Domain.Entities;
using Auth.Domain.Errors;
using FluentValidation;

namespace Auth.Application.Features.Users.ListViews;

/// <summary>What a view holds, in the two commands that write it.</summary>
public interface IUserListViewFields
{
    string Name { get; }
    string Query { get; }
    string Layout { get; }
}

/// <summary>
/// The request rules of a view's fields. Each asks the entity, so the limits are declared once.
/// </summary>
public abstract class UserListViewFieldsValidator<T> : AbstractValidator<T> where T : IUserListViewFields
{
    protected UserListViewFieldsValidator()
    {
        RuleFor(x => x.Name)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode(UserListViewErrors.NameRequired.Code)
            .Must(name => !UserListView.CheckName(name).IsError).WithErrorCode(UserListViewErrors.NameTooLong.Code);

        RuleFor(x => x.Query)
            .Must(query => !UserListView.CheckQuery(query).IsError).WithErrorCode(UserListViewErrors.QueryInvalid.Code);

        RuleFor(x => x.Layout)
            .Must(layout => !UserListView.CheckLayout(layout).IsError).WithErrorCode(UserListViewErrors.LayoutInvalid.Code);
    }
}
