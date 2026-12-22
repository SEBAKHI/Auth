using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when a user account is locked.
/// </summary>
/// <param name="Reason">
/// The administrator's own words, for the audit log. They are written for colleagues, so the
/// person is told that the account was locked and never why.
/// </param>
public record UserLockedEvent(
    Guid UserId,
    DateTime? LockoutEnd,
    Guid LockedBy,
    string? Reason = null) : IDomainEvent;
