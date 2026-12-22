using Auth.Application.DTOs;
using Auth.Domain.Enums;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.GetUsers;

/// <summary>
/// Query to get a paginated list of users. <see cref="IncludeDeleted"/> widens
/// the result to soft-deleted accounts; the endpoint only sets it for callers
/// holding platform user management permission.
/// </summary>
public record GetUsersQuery(
    int PageNumber = 1,
    int PageSize = 20,
    string? SearchTerm = null,
    string? SortBy = null,
    SortDirection SortDirection = SortDirection.Asc,
    bool IncludeDeleted = false) : IRequest<ErrorOr<PagedUsersDto>>
{
    /// <summary>
    /// The caller, for each row's <see cref="UserDto.AllowedActions"/>; null computes none, which a client reads as
    /// allowed.
    /// </summary>
    public Guid? ActorId { get; init; }

    // What the list is narrowed by. UserListFilter says what each one means; these are the ids and
    // values as asked for, and the handler resolves the permission to everything that covers it.

    public bool OnlyDeleted { get; init; }
    public IReadOnlyList<UserStatus> Statuses { get; init; } = [];
    public Guid? RoleId { get; init; }
    public Guid? PermissionId { get; init; }
    public Guid? ApplicationId { get; init; }
    public Guid? OrganizationId { get; init; }
    public AccountType? AccountType { get; init; }

    public bool? TwoFactorEnabled { get; init; }
    public bool? NeverSignedIn { get; init; }
    public bool? HasPassword { get; init; }
    public DateTime? LastLoginFrom { get; init; }
    public DateTime? LastLoginBefore { get; init; }
    public DateTime? CreatedFrom { get; init; }
    public DateTime? CreatedBefore { get; init; }
    public Guid? WithoutRoleId { get; init; }
    public Guid? WithoutPermissionId { get; init; }
}
