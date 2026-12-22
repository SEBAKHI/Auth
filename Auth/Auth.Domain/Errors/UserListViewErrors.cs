using Auth.Domain.Entities;
using ErrorOr;

namespace Auth.Domain.Errors;

/// <summary>
/// Domain errors of the saved views of the Users page.
/// </summary>
public static class UserListViewErrors
{
    public static readonly Error NotFound = Error.NotFound(
        code: "UserListView.NotFound",
        description: "This view was not found, or it is not the caller's to change.");

    public static readonly Error NameRequired = Error.Validation(
        code: "UserListView.NameRequired",
        description: "A view needs a name.");

    public static readonly Error NameTooLong = Error.Validation(
        code: "UserListView.NameTooLong",
        description: "A view's name must not exceed 80 characters.");

    public static readonly Error QueryInvalid = Error.Validation(
        code: "UserListView.QueryInvalid",
        description: "A view's filters must be a query string of at most 1000 characters.");

    public static readonly Error LayoutInvalid = Error.Validation(
        code: "UserListView.LayoutInvalid",
        description: "A view's columns must be a JSON object of at most 4000 characters.");

    public static readonly Error NameTaken = Error.Conflict(
        code: "UserListView.NameTaken",
        description: "The caller already has a view with this name.");

    public static Error TooMany => Error.Conflict(
        code: "UserListView.TooMany",
        description: $"One person may keep at most {UserListView.MaxPerOwner} views.",
        metadata: new() { ["args"] = new object[] { UserListView.MaxPerOwner } });
}
