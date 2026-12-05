using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when the token-exchange grant issued a token (OI-293, RFC 8693): an actor application's
/// server exchanged a person's token for its own application into a token for a target
/// application opened to it, carrying that person's own authority there. Raised for every token
/// issued; the audit keeps the first of each session and target.
/// </summary>
/// <param name="EventId">Generated once, when the event is created.</param>
/// <param name="UserId">The person the token acts for.</param>
/// <param name="SessionId">The person's session in the actor application, the token's <c>sid</c>.</param>
/// <param name="ActorApplicationId">The application whose server acts.</param>
/// <param name="ActorApplicationCode">The actor's code, the issued token's <c>act.sub</c>.</param>
/// <param name="TargetApplicationId">The application the token is for.</param>
/// <param name="TargetApplicationCode">The target's code, the issued token's <c>aud</c>.</param>
/// <param name="IpAddress">The acting server's address.</param>
/// <param name="OccurredAt">When the token was issued.</param>
public sealed record TokenExchangedEvent(
    Guid EventId,
    Guid UserId,
    Guid SessionId,
    Guid ActorApplicationId,
    string ActorApplicationCode,
    Guid TargetApplicationId,
    string TargetApplicationCode,
    string? IpAddress,
    DateTimeOffset OccurredAt) : IDomainEvent;
