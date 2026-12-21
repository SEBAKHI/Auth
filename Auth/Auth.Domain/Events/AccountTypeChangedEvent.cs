using Auth.Domain.Enums;
using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when an account moved between the team and the people who use the applications: by an
/// administrator, or because it was given a permission on the platform.
/// </summary>
public record AccountTypeChangedEvent(
    Guid UserId,
    AccountType From,
    AccountType To,
    Guid ChangedBy) : IDomainEvent;
