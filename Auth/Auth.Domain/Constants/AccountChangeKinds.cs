namespace Auth.Domain.Constants;

/// <summary>
/// What an administrator did to an account, as the <c>account-changed-by-admin</c> notice words it:
/// the values of its <c>ChangeKind</c> variable.
/// </summary>
/// <remarks>
/// The seeded templates test these strings, so renaming one leaves its email without words.
/// </remarks>
public static class AccountChangeKinds
{
    public const string Locked = "locked";
    public const string Unlocked = "unlocked";
    public const string Deactivated = "deactivated";
    public const string Activated = "activated";
    public const string Deleted = "deleted";
    public const string Updated = "updated";
    public const string RoleGiven = "role-given";
    public const string RoleRemoved = "role-removed";
    public const string PermissionGiven = "permission-given";
    public const string PermissionRemoved = "permission-removed";

    /// <summary>Every kind.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        Locked, Unlocked, Deactivated, Activated, Deleted, Updated, RoleGiven, RoleRemoved, PermissionGiven,
        PermissionRemoved,
    ];
}
