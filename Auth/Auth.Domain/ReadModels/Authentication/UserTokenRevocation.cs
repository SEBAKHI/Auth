using Auth.Domain.Events;

namespace Auth.Domain.ReadModels.Authentication;

/// <summary>
/// What revoking every refresh token of a person took away (OI-155 PR B2, owner decision
/// D-B2-4 (a)): the count its callers already acted on, and the sessions it ended, so that each
/// application holding one can be told.
/// </summary>
/// <param name="LiveTokenCount">The tokens that were still live (unrevoked and unexpired) when it
/// ran. Expired rows are swept too but not counted, so zero means the person lost nothing: what a
/// repeated revocation of the same incident looks like.</param>
/// <param name="Sessions">The sessions it ended, each once: those of the live tokens it revoked,
/// with the application on the token, and the unexpired session rows it ended. A token names its
/// session even when the row was already ended by the expiry sweep or was never written.</param>
public sealed record UserTokenRevocation(int LiveTokenCount, IReadOnlyList<SessionEnded> Sessions)
{
    /// <summary>Nothing was live: no token counted, no session ended.</summary>
    public static UserTokenRevocation None { get; } = new(0, []);
}
