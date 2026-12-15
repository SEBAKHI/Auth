using Auth.Application.Configuration;
using Auth_API.Common.RateLimiting;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-326 B2 (T-C2): the window of the <c>authorize</c> policy. A storage ceiling with no number of
/// its own: one window as long as a pending authorization request lives, and the <c>login</c>
/// policy's permits for each of its windows in that lifetime.
/// </summary>
/// <remarks>
/// Program.cs passes it the login policy's two settings and the request lifetime
/// (<see cref="Configuration.RateLimitSubjectGuardTests"/>); the policy as a client meets it is in
/// <see cref="AnonymousEndpointPolicyEndpointTests"/>.
/// </remarks>
public sealed class AuthorizationRequestCeilingTests
{
    [Fact]
    public void For_TheShippedDefaults_IsTwelveHundredAnHour()
    {
        var lifetime = new IdentityProviderSettings().AuthorizationRequestLifetime;

        AuthorizationRequestCeiling.For(new FixedWindowBudget(20, 60), lifetime)
            .Should().Be(new FixedWindowBudget(1200, 3600), "twenty a minute, for the hour a pending request lives");
    }

    [Theory]
    // Fewer sign-in attempts: a lower ceiling.
    [InlineData(10, 60, 60, 600, 3600)]
    // A longer sign-in window: fewer of them in the lifetime.
    [InlineData(20, 120, 60, 600, 3600)]
    // The shortest and the longest lifetime the settings allow: the window follows it.
    [InlineData(20, 60, 5, 100, 300)]
    [InlineData(20, 60, 1440, 28800, 86400)]
    public void For_FollowsTheLoginNumbers_AndTheRequestLifetime(
        int loginPermits, int loginWindowSeconds, int lifetimeMinutes, int permits, int windowSeconds)
    {
        AuthorizationRequestCeiling.For(new FixedWindowBudget(loginPermits, loginWindowSeconds), TimeSpan.FromMinutes(lifetimeMinutes))
            .Should().Be(new FixedWindowBudget(permits, windowSeconds));
    }

    [Fact]
    public void For_ALifetimeOfNoWholeNumberOfLoginWindows_RoundsTheCeilingUp()
    {
        // 300 s holds 300/7 windows of 7 s: 20 x 42.86 = 857.1, and never fewer than the sign-in
        // policy itself would allow in that time.
        AuthorizationRequestCeiling.For(new FixedWindowBudget(20, 7), TimeSpan.FromMinutes(5))
            .Should().Be(new FixedWindowBudget(858, 300));
    }

    [Fact]
    public void For_ALoginWindowLongerThanTheLifetime_StillAdmitsItsShare()
    {
        // 300 s is a twelfth of an hour: 20 x 300/3600 = 1.67, rounded up.
        AuthorizationRequestCeiling.For(new FixedWindowBudget(20, 3600), TimeSpan.FromMinutes(5))
            .Should().Be(new FixedWindowBudget(2, 300));
    }
}
