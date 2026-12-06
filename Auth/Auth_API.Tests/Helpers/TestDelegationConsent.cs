using Auth.Application.Features.Authentication.DelegationConsents;
using Auth.Domain.Interfaces.Repositories;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// The consent check of authorize (OI-293 P5) for a suite that is not about the consent page: no
/// application acts for its users, so the check reads the actor rule once and asks nothing. The
/// consent store is strict, so a suite that reached it without meaning to fails.
/// </summary>
public static class TestDelegationConsent
{
    /// <summary>A check under which no application is an actor application.</summary>
    public static DelegationConsentCheck NotRequired() => new(
        new Mock<IApplicationDelegationGrantRepository>().Object,
        new Mock<IDelegationConsentRepository>(MockBehavior.Strict).Object);
}
