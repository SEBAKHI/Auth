using Auth.Domain.Enums;

namespace Auth.Application.DTOs;

/// <summary>
/// One user who can use a specific permission: granted directly, through an
/// organization, and/or through a role, as the permission itself or as a wildcard
/// that covers it.
/// </summary>
public class PermissionUserDto
{
    public Guid UserId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? FullName { get; set; }
    public string? DisplayName { get; set; }
    public string? ProfileImageUrl { get; set; }
    public UserStatus Status { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public bool ViaDirect { get; set; }
    public bool ViaOrganization { get; set; }
    public bool ViaRole { get; set; }

    /// <summary>
    /// Comma-separated names of the user's assigned roles that contain the permission.
    /// </summary>
    public string? RoleNames { get; set; }

    /// <summary>
    /// Comma-separated wildcard codes (<c>*</c>, <c>users:*</c>) the user can use the permission
    /// through. Null when no wildcard is involved.
    /// </summary>
    public string? WildcardCodes { get; set; }

    /// <summary>
    /// Comma-separated names of the applications the user can use the permission inside, when that
    /// is the only place: a platform permission granted "only inside one application" opens nothing
    /// on the platform. Null when they can use it at its own scope.
    /// </summary>
    public string? OnlyInApplications { get; set; }
}

/// <summary>
/// Paginated result of users granted a permission.
/// </summary>
public class PagedPermissionUsersDto
{
    public IReadOnlyList<PermissionUserDto> Users { get; set; } = [];
    public int TotalCount { get; set; }
    public int PageNumber { get; set; }
    public int PageSize { get; set; }
    public int TotalPages => (int)Math.Ceiling(TotalCount / (double)PageSize);
    public bool HasPreviousPage => PageNumber > 1;
    public bool HasNextPage => PageNumber < TotalPages;
}
