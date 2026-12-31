using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Shared.Http;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-326 PR E at the API: where a pending request counts and against what (T-E5), the partitions this instance
/// found full (review of #233, finding 3), the code budget of each person per kind of arrival at the login
/// numbers (T-E7, R2-10), and the refusal each answers with, named as the rate limiter names its own.
/// </summary>
public sealed class AuthorizationRequestLimitsTests
{
    /// <summary>The login policy's numbers with the defaults: twenty a minute.</summary>
    private static readonly FixedWindowBudget Login = new(20, 60);

    /// <summary>R1's number with the defaults: twenty a minute over an hour.</summary>
    private static readonly FixedWindowBudget Defaults = AuthorizationRequestCeiling.For(Login, TimeSpan.FromHours(1));

    private static readonly DateTimeOffset WindowStart = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    private static DateTime Now => WindowStart.UtcDateTime;

    private readonly FullPendingPartitions _full = new(() => Login);

    #region T-E5: where a pending request counts

    [Theory]
    [InlineData("203.0.113.7", "ip:203.0.113.7", null)]
    [InlineData("::ffff:203.0.113.7", "ip:203.0.113.7", null)]
    [InlineData("2001:db8:1:2::9", "ip:2001:db8:1:2::/64", "ip48:2001:db8:1::/48")]
    public void APendingRequest_CountsOnItsNetwork_AsThePolicyKeyedIt_AndItsSlash48AtFiftyTimes(string address, string key, string? wideKey)
    {
        Defaults.Should().Be(new FixedWindowBudget(1_200, 3_600), "1,200 an hour with the defaults: no number of its own");

        Limits(Request(address)).PendingCeiling(Now).Value
            .Should().Be(new PendingRequestCeiling(key, wideKey, 1_200, 60_000));
    }

    /// <summary>A class the barrier counts apart goes first in both keys: a partition of its own, at the same numbers.</summary>
    [Fact]
    public void WhatTheBarrierCountsApart_IsAPartitionOfItsOwn()
    {
        var context = Request("2001:db8:1:2::9");
        BrowserRequestBarrier.CountVisitorAccountBarApart(context);

        Limits(context).PendingCeiling(Now).Value.Should().Be(new PendingRequestCeiling(
            "visitor-account-bar:ip:2001:db8:1:2::/64", "visitor-account-bar:ip48:2001:db8:1::/48", 1_200, 60_000));
    }

    [Theory]
    [InlineData(false, false, "authorize")]
    [InlineData(true, false, "authorize/48")]
    [InlineData(false, true, "authorize:visitor-account-bar")]
    [InlineData(true, true, "authorize:visitor-account-bar/48")]
    public void APendingRefusal_IsNamedAsTheLimitersWas_AndWaitsUntilTheOldestExpires(bool onWideLayer, bool apart, string limiter)
    {
        var context = Request("2001:db8:1:2::9");
        if (apart)
        {
            BrowserRequestBarrier.CountVisitorAccountBarApart(context);
        }

        var limits = Limits(context);
        var ceiling = limits.PendingCeiling(Now).Value;

        var error = limits.RefusePending(ceiling, new PendingRequestRefusal(Now.AddSeconds(95), onWideLayer), Now);

        error.Should().Be(UserErrors.AccountLockedUntil(null), "a placeholder the result filter replaces with the limiter's 429");
        limits.Refusal.Should().Be(new SignInRefusal(limiter, TimeSpan.FromSeconds(95)));
    }

    [Fact]
    public void APendingRefusal_WhoseFirstPlaceHasFreedAlready_WaitsNothing_AndIsNotRemembered()
    {
        var limits = Limits(Request("203.0.113.7"));
        var ceiling = limits.PendingCeiling(Now).Value;

        limits.RefusePending(ceiling, new PendingRequestRefusal(Now.AddSeconds(-1), false), Now);

        limits.Refusal!.RetryAfter.Should().Be(TimeSpan.Zero);
        Limits(Request("203.0.113.7")).PendingCeiling(Now).IsError.Should().BeFalse("nothing is full any more");
    }

    [Fact]
    public void TheLimits_AreReadInsideTheRequestTheyBound_Only()
    {
        var limits = new AuthorizationRequestLimits(new HttpContextAccessor(), Budget(new SettableClock(), () => Login), () => Defaults, _full);

        limits.Invoking(l => l.PendingCeiling(Now)).Should().Throw<InvalidOperationException>();
    }

    #endregion

    #region Review of #233, finding 3: a full partition is refused here, not counted again

    /// <summary>
    /// A network the database found full is refused from memory, with the wait shrinking, until its first place
    /// frees; then the database is asked again. Another network has room. Deliberate break: never consult the
    /// memory; red.
    /// </summary>
    [Fact]
    public void AFullNetwork_IsRefusedFromMemory_UntilItsFirstPlaceFrees()
    {
        var first = Limits(Request("203.0.113.7"));
        first.RefusePending(first.PendingCeiling(Now).Value, new PendingRequestRefusal(Now.AddSeconds(60), false), Now);

        var next = Limits(Request("203.0.113.7"));
        next.PendingCeiling(Now.AddSeconds(10)).FirstError.Should().Be(UserErrors.AccountLockedUntil(null));
        next.Refusal.Should().Be(new SignInRefusal("authorize", TimeSpan.FromSeconds(50)), "the same refusal, its wait 10 s shorter");

        Limits(Request("203.0.113.7")).PendingCeiling(Now.AddSeconds(60)).IsError.Should().BeFalse("its first place has freed: ask again");
        Limits(Request("203.0.113.8")).PendingCeiling(Now.AddSeconds(10)).IsError.Should().BeFalse("another network has room");
    }

    /// <summary>A full /48 is refused from memory for every network in it, named as the /48's refusal.</summary>
    [Fact]
    public void AFullSlash48_IsRefusedFromMemory_ForEveryNetworkInIt()
    {
        var first = Limits(Request("2001:db8:1:2::9"));
        first.RefusePending(first.PendingCeiling(Now).Value, new PendingRequestRefusal(Now.AddSeconds(60), OnWideLayer: true), Now);

        var neighbour = Limits(Request("2001:db8:1:7::1"));
        neighbour.PendingCeiling(Now).IsError.Should().BeTrue("another /64 of the full /48");
        neighbour.Refusal.Should().Be(new SignInRefusal("authorize/48", TimeSpan.FromSeconds(60)));

        Limits(Request("2001:db8:2:2::9")).PendingCeiling(Now).IsError.Should().BeFalse("another /48 has room");
    }

    /// <summary>
    /// Review of #233, R2-2: a full partition is remembered for one login window at most, however long its
    /// refusal's wait, so a place a completed request freed is seen within that window. Within it a request
    /// is refused from memory, with the database's wait, and the database is asked once; after it the
    /// database is asked again and, a place having freed, stores the request. Deliberate break: remember the
    /// partition until its refusal's wait; red.
    /// </summary>
    [Fact]
    public void AFullPartition_IsRememberedForOneLoginWindowAtMost_ThenTheDatabaseStoresWhatFreed()
    {
        var asked = 0;
        PendingRequestRefusal? database = new PendingRequestRefusal(Now.AddMinutes(50), OnWideLayer: false);

        // The handler's order: the memory first, then the database's count, whose refusal is remembered.
        (bool Stored, SignInRefusal? Refusal) Store(DateTime at)
        {
            var limits = Limits(Request("203.0.113.7"));
            var ceiling = limits.PendingCeiling(at);
            if (ceiling.IsError)
            {
                return (false, limits.Refusal);
            }

            asked++;
            if (database is { } refusal)
            {
                limits.RefusePending(ceiling.Value, refusal, at);
                return (false, limits.Refusal);
            }

            return (true, null);
        }

        Store(Now).Should().Be((false, new SignInRefusal("authorize", TimeSpan.FromMinutes(50))), "the database finds the network full");
        Store(Now.AddSeconds(59)).Should().Be(
            (false, new SignInRefusal("authorize", TimeSpan.FromMinutes(50) - TimeSpan.FromSeconds(59))),
            "refused from memory a second before one login window ends, with the database's wait");
        asked.Should().Be(1, "the database is asked once in the window");

        database = null; // a completed request frees a place
        Store(Now.AddSeconds(60)).Should().Be((true, null), "one login window on, the database is asked again and stores it");
        asked.Should().Be(2);
    }

    [Fact]
    public void ASavedChangeOfTheNumber_AsksTheDatabaseAgain()
    {
        var first = Limits(Request("203.0.113.7"));
        first.RefusePending(first.PendingCeiling(Now).Value, new PendingRequestRefusal(Now.AddSeconds(60), false), Now);

        var raised = () => new FixedWindowBudget(2_400, 3_600);
        new AuthorizationRequestLimits(Accessor(Request("203.0.113.7")), Budget(new SettableClock(), () => Login), raised, _full)
            .PendingCeiling(Now).IsError.Should().BeFalse("the memory is of the ceiling that refused");
    }

    #endregion

    #region T-E7 and R2-10: the code budget of each person, per kind of arrival, at the login numbers

    [Fact]
    public void TenApplicationsOpened_AreNeverRefused()
    {
        var limits = Limits(Request("203.0.113.7"));
        var person = Guid.NewGuid();

        for (var application = 0; application < 10; application++)
        {
            limits.TakeCode(person).IsError.Should().BeFalse("application {0}: within the login policy's twenty a minute", application + 1);
        }

        limits.Refusal.Should().BeNull();
    }

    /// <summary>
    /// The login policy's number of codes in a login window, then the limiter's refusal with a wait until that
    /// window ends; another person has a budget of their own, and the next window is whole again. Deliberate
    /// break: issue a code without taking one (the handler's test is red).
    /// </summary>
    [Fact]
    public void PastItsNumber_ACodeIsRefusedUntilTheLoginWindowEnds_AnotherPersonHasTheirOwn_AndTheNextWindowIsWhole()
    {
        var clock = new SettableClock { Now = WindowStart.AddSeconds(20) };
        var codes = Budget(clock, () => Login);
        var person = Guid.NewGuid();

        for (var code = 0; code < Login.PermitLimit; code++)
        {
            codes.TryTake("", person, out _).Should().BeTrue("code {0} of the login policy's twenty a minute", code + 1);
        }

        var limits = new AuthorizationRequestLimits(Accessor(Request("203.0.113.7")), codes, () => Defaults, _full);
        limits.TakeCode(person).FirstError.Should().Be(UserErrors.AccountLockedUntil(null));
        limits.Refusal.Should().Be(new SignInRefusal("authorize-code", TimeSpan.FromSeconds(40), person.ToString()),
            "the person's own, until the login window ends, 40 s on");

        codes.TryTake("", Guid.NewGuid(), out _).Should().BeTrue("another person has a budget of their own");

        clock.Now = WindowStart.AddSeconds(60);
        codes.TryTake("", person, out var wait).Should().BeTrue("the next login window is whole");
        wait.Should().Be(TimeSpan.Zero);
    }

    /// <summary>
    /// R2-10 (owner, row 487): a code counts in the class the barrier counts its request in. A class spent to
    /// its last code refuses, named so, while the person's own requests still get theirs. Deliberate break: key
    /// the budget without the class; red.
    /// </summary>
    [Fact]
    public void AClassApart_SpendsItsOwnWindow_AndThePersonsOwnStaysWhole()
    {
        var codes = Budget(new SettableClock { Now = WindowStart }, () => Login);
        var person = Guid.NewGuid();
        var apart = Request("203.0.113.7");
        BrowserRequestBarrier.CountVisitorAccountBarApart(apart);
        var fromApart = new AuthorizationRequestLimits(Accessor(apart), codes, () => Defaults, _full);

        for (var code = 0; code < Login.PermitLimit; code++)
        {
            fromApart.TakeCode(person).IsError.Should().BeFalse("code {0} of the class's own window", code + 1);
        }

        fromApart.TakeCode(person).IsError.Should().BeTrue("the class's window is spent");
        fromApart.Refusal.Should().Be(new SignInRefusal("authorize-code:visitor-account-bar", TimeSpan.FromSeconds(60), person.ToString()),
            "named by its class, as R1's refusal is, and by the person whose window it is");

        var own = new AuthorizationRequestLimits(Accessor(Request("203.0.113.7")), codes, () => Defaults, _full);
        own.TakeCode(person).IsError.Should().BeFalse("the person's own class is whole");
        own.Refusal.Should().BeNull();
    }

    [Fact]
    public void ASavedChange_OpensFreshWindows()
    {
        var clock = new SettableClock { Now = WindowStart };
        var version = 1;
        var codes = new AuthorizationCodeBudget(() => version, () => new FixedWindowBudget(1, 60), clock);
        var person = Guid.NewGuid();

        codes.TryTake("", person, out _).Should().BeTrue();
        codes.TryTake("", person, out _).Should().BeFalse();

        version = 2;
        codes.TryTake("", person, out _).Should().BeTrue("the settings version is in every key");
    }

    #endregion

    private AuthorizationRequestLimits Limits(HttpContext context) =>
        new(Accessor(context), Budget(new SettableClock { Now = WindowStart }, () => Login), () => Defaults, _full);

    private static AuthorizationCodeBudget Budget(TimeProvider clock, Func<FixedWindowBudget> numbers) => new(() => 0, numbers, clock);

    private static HttpContext Request(string address)
    {
        var context = new DefaultHttpContext { RequestServices = GatewayForwarding.ResolverOnly() };
        context.Request.Path = "/api/v1/Auth/authorize";
        context.Request.ForwardedFor(address);
        return context;
    }

    private static IHttpContextAccessor Accessor(HttpContext context) => new HttpContextAccessor { HttpContext = context };

    private sealed class SettableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = WindowStart;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
