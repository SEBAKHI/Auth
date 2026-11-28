namespace Auth.Application.Interfaces;

/// <summary>
/// The queue of back-channel logout notices (OpenID Connect Back-Channel Logout 1.0, OI-155 PR B2):
/// one per ended session an application may have to be told about. A background sender drains it,
/// resolves the application and its registered address, and posts a signed logout token there.
/// </summary>
/// <remarks>
/// Best effort and in memory, on purpose (ADR 0006): the refresh refusal stays the backstop, so a
/// notice lost to a restart or a full queue costs at most one access-token lifetime.
/// </remarks>
public interface IBackchannelLogoutQueue
{
    /// <summary>
    /// Adds a notice without waiting, without I/O and without throwing. False when the queue is
    /// full: the notice is dropped, logged at Warning and counted.
    /// </summary>
    bool TryEnqueue(BackchannelLogoutNotice notice);
}

/// <summary>One ended session an application may have to be told about.</summary>
/// <param name="SessionId">The ended session: the <c>sid</c> of its access tokens.</param>
/// <param name="UserId">Its person, when the path that ended it knew; otherwise read from the row.</param>
/// <param name="ApplicationId">Its application, when the path knew; otherwise read from the row.</param>
public sealed record BackchannelLogoutNotice(Guid SessionId, Guid? UserId, Guid? ApplicationId);
