using Auth.Domain.Enums;
using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised once by each path that ends sessions (OI-155 PR B2, amendment A-D5), after its writes:
/// the sessions it ended, so that each application holding one can be told (back-channel logout).
/// Published inside a <c>try/catch</c> with <c>CancellationToken.None</c>: the sessions have
/// ended either way, and a failure here never reaches the caller.
/// </summary>
/// <param name="EventId">Generated once, when the event is created.</param>
/// <param name="UserId">The person whose sessions ended; null when the path ended sessions by
/// id only (one session, or an application's sessions across people).</param>
/// <param name="Sessions">The sessions ended, each once.</param>
/// <param name="ApplicationsKnown">Whether each session's <see cref="SessionEnded.ApplicationId"/>
/// is what its row says (null then means a platform app's own sign-in, which is told nothing);
/// false when the path knew only the ids, and the application must be read from the row.</param>
/// <param name="Origin">Who ended them, for the application that held them.</param>
/// <param name="TriggeredBy">Who asked for the end, when someone did; null for a system reaction.</param>
/// <param name="OccurredAt">When the sessions ended.</param>
public sealed record SessionsEndedEvent(
    Guid EventId,
    Guid? UserId,
    IReadOnlyList<SessionEnded> Sessions,
    bool ApplicationsKnown,
    SessionEndOrigin Origin,
    Guid? TriggeredBy,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>One session a path ended.</summary>
/// <param name="SessionId">The session id: the <c>sid</c> of its access tokens.</param>
/// <param name="ApplicationId">The application that held it, when the path knew it.</param>
public sealed record SessionEnded(Guid SessionId, Guid? ApplicationId)
{
    /// <summary>
    /// Each session once, in order of first appearance, with the application the first of its
    /// entries that names one names: a session found both from its row and from its token comes
    /// back twice, and only a platform sign-in has no application.
    /// </summary>
    public static IReadOnlyList<SessionEnded> EachOnce(IEnumerable<SessionEnded> sessions) =>
        [.. sessions
            .GroupBy(session => session.SessionId)
            .Select(group => new SessionEnded(
                group.Key, group.Select(session => session.ApplicationId).FirstOrDefault(id => id.HasValue)))];
}
