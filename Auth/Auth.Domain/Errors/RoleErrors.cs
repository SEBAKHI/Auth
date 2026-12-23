using ErrorOr;

namespace Auth.Domain.Errors;

/// <summary>
/// Domain errors related to role operations.
/// </summary>
public static class RoleErrors
{
    public static Error NotFound(Guid roleId) => Error.NotFound(
        code: "Role.NotFound",
        description: $"Role with ID '{roleId}' was not found.",
        metadata: new() { ["args"] = new object[] { roleId } });

    public static Error NotFoundByCode(string code) => Error.NotFound(
        code: "Role.NotFoundByCode",
        description: $"Role with code '{code}' was not found.",
        metadata: new() { ["args"] = new object[] { code } });

    public static Error DuplicateCode(string code, Guid applicationId) => Error.Conflict(
        code: "Role.DuplicateCode",
        description: $"A role with code '{code}' already exists in this application.",
        metadata: new() { ["args"] = new object[] { code } });

    public static Error CannotDeleteSystemRole => Error.Forbidden(
        code: "Role.CannotDeleteSystemRole",
        description: "System roles cannot be deleted.");

    public static Error CannotModifySystemRole => Error.Forbidden(
        code: "Role.CannotModifySystemRole",
        description: "System roles cannot be modified.");

    public static Error RoleInactive => Error.Forbidden(
        code: "Role.Inactive",
        description: "This role is currently inactive.");

    public static Error RoleAlreadyAssigned(Guid userId, Guid roleId) => Error.Conflict(
        code: "Role.AlreadyAssigned",
        description: "This role is already assigned to the user.");

    public static Error RoleNotAssigned(Guid userId, Guid roleId) => Error.NotFound(
        code: "Role.NotAssigned",
        description: "This role is not assigned to the user.");

    public static Error CannotRemoveLastAdminRole => Error.Forbidden(
        code: "Role.CannotRemoveLastAdmin",
        description: "Cannot remove the last admin role. At least one admin must remain.");

    /// <summary>
    /// A permission added to a platform role reaches everybody who holds the role, so each of them
    /// needs a password or an authenticator app first
    /// (<see cref="UserErrors.PlatformAuthorityNeedsPasswordOrApp"/>). The sentence says how to find them.
    /// </summary>
    public static readonly Error HolderNeedsPasswordOrApp = Error.Conflict(
        code: "Role.HolderNeedsPasswordOrApp",
        description: "Somebody who has this role has neither a password nor an authenticator app, so the role cannot be given a permission on the platform. To find them, open the Users page and filter by this role and by \"No password\" in both tabs, deleted accounts included. They set a password or add the app, or you take the role from them, then try again. An account waiting for deletion stops counting once it is deleted.");

    public static readonly Error CannotUpdateSystemRole = Error.Forbidden(
        code: "Role.CannotUpdateSystemRole",
        description: "System roles cannot be modified.");

    public static readonly Error PermissionNotForApplication = Error.Validation(
        code: "Role.PermissionNotForApplication",
        description: "The permission belongs to a different application than the role.");
}
