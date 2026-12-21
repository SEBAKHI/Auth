using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when the membership role of an organization's member changed.
/// </summary>
/// <param name="OrganizationId">The organization.</param>
/// <param name="UserId">The member.</param>
/// <param name="OldRoleId">The role before.</param>
/// <param name="OldRoleName">Its name; null when that role is gone.</param>
/// <param name="NewRoleId">The role after.</param>
/// <param name="NewRoleName">Its name.</param>
/// <param name="ChangedBy">Who changed it.</param>
public record OrganizationMemberRoleChangedEvent(
    Guid OrganizationId,
    Guid UserId,
    Guid OldRoleId,
    string? OldRoleName,
    Guid NewRoleId,
    string NewRoleName,
    Guid ChangedBy) : IDomainEvent;
