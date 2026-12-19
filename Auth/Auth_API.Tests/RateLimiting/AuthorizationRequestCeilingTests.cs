using Auth.Application.Configuration;
using Auth_API.Common.RateLimiting;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-326 B2 (T-C2), and R1's number since PR E: a storage ceiling with no number of its own. One window
/// as long as a pending authorization request lives, and the <c>login</c> policy's permits for each of
/// its windows in that lifetime.
/// </summary>
/// <remarks>
/// Program.cs passes it the login policy's two settings and the request lifetime
/// (<see cref="Configuration.RateLimitSubjectGuardTests.TheAuthorizationRequestLimits_AreRegisteredAsTheyMustBe"/>);
/// R1 as a client meets it is in <see cref="AnonymousEndpointPolicyEndpointTests"/>.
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
        // The login permits times the lifetime over the login window, rounded up: 20 x 300 / 7 is
        // 857.1, so 858.
        AuthorizationRequestCeiling.For(new FixedWindowBudget(20, 7), TimeSpan.FromMinutes(5))
            .Should().Be(new FixedWindowBudget(858, 300));
    }

    /// <summary>
    /// Review round 2 (R2-7): an exact quotient stays exact. In floating point, 300/9 x 30 is a hair
    /// above 1,000 and rounds up to 1,001; the ceiling is worked out in integers.
    /// </summary>
    [Theory]
    [InlineData(30, 9, 1000)]
    [InlineData(60, 9, 2000)]
    [InlineData(30, 18, 500)]
    [InlineData(60, 18, 1000)]
    [InlineData(30, 36, 250)]
    [InlineData(60, 36, 500)]
    public void For_AnExactQuotient_IsExact(int permits, int windowSeconds, int ceiling)
    {
        AuthorizationRequestCeiling.For(new FixedWindowBudget(permits, windowSeconds), TimeSpan.FromMinutes(5))
            .Should().Be(new FixedWindowBudget(ceiling, 300));
    }

    [Fact]
    public void For_TheLargestNumbers_StayWithinWhatALimiterTakes()
    {
        AuthorizationRequestCeiling.For(new FixedWindowBudget(int.MaxValue, 1), TimeSpan.FromDays(1))
            .Should().Be(new FixedWindowBudget(int.MaxValue, 86400));
    }

    [Fact]
    public void For_ALoginWindowLongerThanTheLifetime_StillAdmitsItsShare()
    {
        // 300 s is a twelfth of an hour: 20 x 300/3600 = 1.67, rounded up.
        AuthorizationRequestCeiling.For(new FixedWindowBudget(20, 3600), TimeSpan.FromMinutes(5))
            .Should().Be(new FixedWindowBudget(2, 300));
    }
}
