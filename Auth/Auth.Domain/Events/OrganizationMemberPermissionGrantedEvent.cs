using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when a member of an organization was given a permission of an application directly,
/// outside any role.
/// </summary>
public record OrganizationMemberPermissionGrantedEvent(
    Guid OrganizationId,
    Guid UserId,
    Guid ApplicationId,
    Guid PermissionId,
    string PermissionCode,
    DateTime? ExpiresAt,
    Guid GrantedBy) : IDomainEvent;
