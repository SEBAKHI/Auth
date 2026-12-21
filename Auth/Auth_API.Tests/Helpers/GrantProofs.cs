using Auth.Application.Common;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using ErrorOr;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// The proof an administrator gives before platform authority changes hands
/// (<see cref="PlatformGrantProof"/>), given or missing.
/// </summary>
internal static class GrantProofs
{
    /// <summary>A session that has just proved who it is.</summary>
    public static PlatformGrantProof Given() => new(Guard(proved: true).Object);

    /// <summary>The guard itself, to see whether, and for whom, it was asked.</summary>
    public static Mock<IReauthenticationGuard> Guard(bool proved)
    {
        var guard = new Mock<IReauthenticationGuard>();
        guard
            .Setup(g => g.EnsureRecentSignInAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(proved
                ? new RecentSession(Guid.NewGuid(), null)
                : (ErrorOr<RecentSession>)AuthErrors.ReauthenticationRequired);
        return guard;
    }
}
