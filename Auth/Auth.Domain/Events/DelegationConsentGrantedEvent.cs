using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when a person agreed, on the consent page, that an actor application may act for them in
/// the applications opened to it (OI-293 P5). Raised only when the agreement was stored now, never
/// for one already given for the same program address.
/// </summary>
/// <param name="EventId">Generated once, when the event is created.</param>
/// <param name="UserId">The person who agreed; also the one who triggered it.</param>
/// <param name="ApplicationId">The actor application.</param>
/// <param name="ApplicationCode">The actor's code, for the audit row.</param>
/// <param name="RedirectOrigin">The origin of the program's registered redirect URI.</param>
/// <param name="IpAddress">The browser's address.</param>
/// <param name="OccurredAt">When the agreement was stored.</param>
public sealed record DelegationConsentGrantedEvent(
    Guid EventId,
    Guid UserId,
    Guid ApplicationId,
    string ApplicationCode,
    string RedirectOrigin,
    string? IpAddress,
    DateTimeOffset OccurredAt) : IDomainEvent;
