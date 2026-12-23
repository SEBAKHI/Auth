using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using ErrorOr;
using Moq;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// The two transactions a sign-in opens under the owner's lock (OI-114), answered as the repositories answer
/// when the account still stands as the sign-in read it.
/// </summary>
internal static class SignInWriteDoubles
{
    /// <summary>The session's row and its first token are written together.</summary>
    /// <param name="onWrite">Receives the two, as they would be stored.</param>
    public static Mock<IUserSessionRepository> WritesSignIns(
        this Mock<IUserSessionRepository> sessions, Action<UserSession, RefreshToken>? onWrite = null)
    {
        sessions
            .Setup(r => r.CreateWithFirstTokenAsync(
                It.IsAny<UserSession>(), It.IsAny<RefreshToken>(), It.IsAny<SignInPremise>(), It.IsAny<CancellationToken>()))
            .Callback((UserSession session, RefreshToken token, SignInPremise _, CancellationToken _) => onWrite?.Invoke(session, token))
            .ReturnsAsync(Result.Success);
        return sessions;
    }

    /// <summary>The account changed since the sign-in read it: nothing is written.</summary>
    public static Mock<IUserSessionRepository> RefusesSignIns(this Mock<IUserSessionRepository> sessions, Error refusal)
    {
        sessions
            .Setup(r => r.CreateWithFirstTokenAsync(
                It.IsAny<UserSession>(), It.IsAny<RefreshToken>(), It.IsAny<SignInPremise>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(refusal);
        return sessions;
    }

    /// <summary>A sign-in's second step is opened.</summary>
    /// <param name="onOpen">Receives the step, as it would be stored.</param>
    public static Mock<ITwoFactorChallengeRepository> OpensSignInSteps(
        this Mock<ITwoFactorChallengeRepository> challenges, Action<TwoFactorChallenge>? onOpen = null)
    {
        challenges
            .Setup(r => r.OpenSignInStepAsync(
                It.IsAny<TwoFactorChallenge>(), It.IsAny<SignInPremise>(), It.IsAny<CancellationToken>()))
            .Callback((TwoFactorChallenge challenge, SignInPremise _, CancellationToken _) => onOpen?.Invoke(challenge))
            .ReturnsAsync(Result.Success);
        return challenges;
    }
}
