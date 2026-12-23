using Auth.Domain.Enums;

namespace Auth.Domain.ReadModels.Access;

/// <summary>
/// What a list of accounts is narrowed by. Every member left at its default narrows nothing, and
/// the ones that are set all apply together.
/// </summary>
public sealed record UserListFilter
{
    /// <summary>Matched against the address and the names, as every user search is.</summary>
    public string? SearchTerm { get; init; }

    /// <summary>
    /// Adds soft-deleted accounts to the list. The caller gates it behind user management
    /// permission.
    /// </summary>
    public bool IncludeDeleted { get; init; }

    /// <summary>Only soft-deleted accounts, whatever else says; gated as <see cref="IncludeDeleted"/> is.</summary>
    public bool OnlyDeleted { get; init; }

    /// <summary>
    /// Live accounts in any of these states. A deleted account shows as deleted whatever its
    /// stored status, so it is added by <see cref="IncludeDeleted"/> and never by a status.
    /// </summary>
    public IReadOnlyList<UserStatus> Statuses { get; init; } = [];

    /// <summary>Holders of this role, directly or through an organization, as the role's own page lists them.</summary>
    public Guid? RoleId { get; init; }

    /// <summary>Everyone who can use this permission, as the permission's own page lists them.</summary>
    public PermissionCoverage? Permission { get; init; }

    /// <summary>
    /// People of this application: attached to it (invited, or holding a role in it), or signed in
    /// to it at least once. An application open to everyone attaches nobody, so without the second
    /// half its own users would never be found.
    /// </summary>
    public Guid? ApplicationId { get; init; }

    /// <summary>Current members of this organization.</summary>
    public Guid? OrganizationId { get; init; }

    public bool? TwoFactorEnabled { get; init; }

    /// <summary>
    /// The team, or the people who use the applications; null lists both. Whoever holds authority
    /// over the platform is in the team (<see cref="Entities.User.ListedAs"/>).
    /// </summary>
    public AccountType? AccountType { get; init; }

    /// <summary>True for accounts that never signed in, false for those that did.</summary>
    public bool? NeverSignedIn { get; init; }

    /// <summary>
    /// False for accounts with no password (added with the welcome message, or from Google or Apple, or
    /// whose owner removed it), true for those with one.
    /// </summary>
    public bool? HasPassword { get; init; }

    /// <summary>Last signed in at or after this instant (UTC).</summary>
    public DateTime? LastLoginFrom { get; init; }

    /// <summary>Last signed in before this instant (UTC); an account that never did is not one of them.</summary>
    public DateTime? LastLoginBefore { get; init; }

    /// <summary>Created at or after this instant (UTC).</summary>
    public DateTime? CreatedFrom { get; init; }

    /// <summary>Created before this instant (UTC).</summary>
    public DateTime? CreatedBefore { get; init; }

    /// <summary>
    /// Leaves out accounts that hold this role by a direct assignment at the scope a new one would
    /// be written at, which is who assigning it again would be refused for.
    /// </summary>
    public Guid? WithoutRoleId { get; init; }

    /// <summary><see cref="WithoutRoleId"/> for a permission granted directly.</summary>
    public Guid? WithoutPermissionId { get; init; }
}
