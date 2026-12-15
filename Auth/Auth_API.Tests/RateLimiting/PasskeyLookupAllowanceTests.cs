using System.Collections;
using System.Reflection;
using Auth.Application.Interfaces;
using Auth.Shared.RateLimiting;
using Auth_API.Common.RateLimiting;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-326 B2 (T-C5): the passkey lookups one network may have unanswered in a window. A lookup
/// takes a place when it arrives; a sign-in of the account it asked about, from the same network
/// and within the window, gives it back, in the very windows it took it from. A lookup of an
/// address no account has never gets it back.
/// </summary>
/// <remarks>
/// Each lookup goes through the request's <see cref="PasskeyLookupContext"/>, as the middleware
/// and the handler use it. The same allowance on the real controllers, with the three sign-ins and
/// the limiter's refusal: <see cref="PasskeyLookupAllowanceEndpointTests"/>.
/// </remarks>
public sealed class PasskeyLookupAllowanceTests
{
    private const string Office = "2001:db8:1:aaaa::10";

    private static readonly Guid Person1 = Guid.NewGuid();
    private static readonly Guid Person2 = Guid.NewGuid();

    private static PasskeyLookupAllowance Allowance(int perNetwork = 20, TimeProvider? clock = null) =>
        new(() => 0, () => new FixedWindowBudget(perNetwork, 60), clock);

    /// <summary>One lookup as the middleware and the handler see it: its place, then the account its address belongs to, if any.</summary>
    private static PasskeyLookupAdmission Look(PasskeyLookupAllowance allowance, string address, Guid? account)
    {
        var (admission, lookup) = Admit(allowance, address);
        if (account is { } id)
        {
            lookup.AccountAsked(SignInProof.Account(id));
        }

        return admission;
    }

    /// <summary>A lookup's place, held in its request's context, before its read names an account.</summary>
    private static (PasskeyLookupAdmission Admission, PasskeyLookupContext Lookup) Admit(PasskeyLookupAllowance allowance, string address)
    {
        var admission = allowance.TryTake(RateLimitAddress.Parse(address));
        var lookup = new PasskeyLookupContext(allowance);
        lookup.Hold(admission);
        return (admission, lookup);
    }

    /// <summary>A sign-in of <paramref name="account"/> from <paramref name="address"/>, as its success mark answers the lookups.</summary>
    private static void SignedIn(PasskeyLookupAllowance allowance, string address, Guid account) =>
        allowance.Answered(RateLimitAddress.Parse(address), SignInProof.Account(account));

    [Fact]
    public void TwentyLookupsThatNoSignInFollowed_TheTwentyFirstIsRefused_WithTheWindowsWait()
    {
        var allowance = Allowance();
        for (var i = 0; i < 20; i++)
        {
            Look(allowance, Office, Person1).IsAdmitted.Should().BeTrue();
        }

        var refused = Look(allowance, Office, Person1);

        refused.IsAdmitted.Should().BeFalse();
        refused.RetryAfter.Should().Be(TimeSpan.FromSeconds(60), "the window's length, as a window's own refusal tells it");
        refused.OnWideLayer.Should().BeFalse();
    }

    [Fact]
    public void LookupsThatTheirAccountsSignInFollows_AllPass_PastTwenty()
    {
        var allowance = Allowance();
        for (var i = 0; i < 100; i++)
        {
            var account = i % 2 == 0 ? Person1 : Person2;
            Look(allowance, Office, account).IsAdmitted.Should().BeTrue("lookup {0} was followed by its account's sign-in", i + 1);
            SignedIn(allowance, Office, account);
        }
    }

    [Fact]
    public void OneSignIn_GivesBackOneLookup()
    {
        var allowance = Allowance();
        for (var i = 0; i < 20; i++)
        {
            Look(allowance, Office, Person1);
        }

        SignedIn(allowance, Office, Person1);

        Look(allowance, Office, Person1).IsAdmitted.Should().BeTrue("one place came back");
        Look(allowance, Office, Person1).IsAdmitted.Should().BeFalse("and only one");
    }

    [Fact]
    public void ALookupOfAnAddressNoAccountHas_NeverGetsItsPlaceBack()
    {
        var allowance = Allowance();
        for (var i = 0; i < 20; i++)
        {
            Look(allowance, Office, account: null);
        }

        SignedIn(allowance, Office, Person1);
        SignedIn(allowance, Office, Person2);

        Look(allowance, Office, account: null).IsAdmitted.Should().BeFalse("no sign-in can answer a lookup no account was named in");
    }

    [Fact]
    public void ASignInFromAnotherNetwork_OrOfAnotherAccount_GivesNothingBack()
    {
        var allowance = Allowance();
        for (var i = 0; i < 20; i++)
        {
            Look(allowance, Office, Person1);
        }

        SignedIn(allowance, "2001:db8:1:bbbb::10", Person1);
        SignedIn(allowance, "203.0.113.7", Person1);
        SignedIn(allowance, Office, Person2);

        Look(allowance, Office, Person1).IsAdmitted.Should().BeFalse("only that account's own sign-in, from the office's /64, answers the office's lookups of that account");
    }

    [Fact]
    public void TwoAddressesOfOneSlash64_AreOneNetwork_ForTheLookupsAndForTheSignIn()
    {
        var allowance = Allowance();
        for (var i = 1; i <= 20; i++)
        {
            Look(allowance, $"2001:db8:1:aaaa::{i:x}", Person1).IsAdmitted.Should().BeTrue();
        }

        Look(allowance, "2001:db8:1:aaaa::ff", Person1).IsAdmitted.Should().BeFalse("one /64 is one network");

        SignedIn(allowance, "2001:db8:1:aaaa::abc", Person1);

        Look(allowance, "2001:db8:1:aaaa::ff", Person1).IsAdmitted.Should().BeTrue("a sign-in from any address of the /64 answers its lookups");
    }

    [Fact]
    public void TheSlash48_RefusesAtFiftyAllowances_AndItsRefusalHoldsNoPlaceOfTheSlash64()
    {
        var allowance = Allowance();
        for (var network = 0; network < 50; network++)
        {
            for (var i = 0; i < 20; i++)
            {
                Look(allowance, $"2001:db8:2:{network:x}::1", Person1).IsAdmitted.Should().BeTrue();
            }
        }

        for (var i = 0; i < 25; i++)
        {
            var refused = Look(allowance, "2001:db8:2:ff::1", account: null);
            refused.IsAdmitted.Should().BeFalse();
            refused.OnWideLayer.Should().BeTrue("the /48's fifty allowances are spent");
        }

        SignedIn(allowance, "2001:db8:2:0::1", Person1);

        Look(allowance, "2001:db8:2:ff::1", account: null).IsAdmitted
            .Should().BeTrue("the sign-in gave one place back in the /48, and its refusals took none from the /64's own");
    }

    [Fact]
    public void ASignInAfterItsLookupsWindowEnded_GivesNothingToTheNextWindow()
    {
        var clock = new SteppingClock();
        var allowance = Allowance(perNetwork: 2, clock: clock);
        Look(allowance, Office, Person1);
        Look(allowance, Office, Person1);

        clock.Advance(TimeSpan.FromSeconds(61));
        Look(allowance, Office, account: null).IsAdmitted.Should().BeTrue("a window of its own");
        Look(allowance, Office, account: null).IsAdmitted.Should().BeTrue();

        SignedIn(allowance, Office, Person1);

        Look(allowance, Office, account: null).IsAdmitted
            .Should().BeFalse("the lookups the sign-in answers took their places in a window that has ended");
    }

    [Fact]
    public void ASignIn_GivesBackToTheVeryWindowsItsLookupTookFrom_WhenTheSlash48sWindowTurnedOverBetween()
    {
        var clock = new SteppingClock();
        // Each /64: 2 a window; the /48: 100.
        var allowance = Allowance(perNetwork: 2, clock: clock);
        const string office = "2001:db8:3:aaaa::10";

        Look(allowance, "2001:db8:3:bbbb::1", account: null);
        clock.Advance(TimeSpan.FromSeconds(30));
        // The office's window ends at +90, the /48's at +60.
        Look(allowance, office, Person1);
        clock.Advance(TimeSpan.FromSeconds(31));
        // The same office window; the /48's has turned over.
        Look(allowance, office, Person1);

        // Answers the latest lookup: its place in the /48's new window.
        SignedIn(allowance, office, Person1);

        for (var network = 0; network < 50; network++)
        {
            Look(allowance, $"2001:db8:3:{network:x}::1", account: null).IsAdmitted.Should().BeTrue();
            Look(allowance, $"2001:db8:3:{network:x}::1", account: null).IsAdmitted
                .Should().BeTrue("the /48's new window has all of its hundred places: the sign-in gave back the one taken there");
        }

        Look(allowance, "2001:db8:3:cccc::1", account: null).OnWideLayer.Should().BeTrue("and no more");
    }

    /// <summary>
    /// Review round (finding 3): the /48 is asked first, so a lookup it refuses leaves no window of
    /// its network behind, and a sender rotating /64s inside a full /48 adds nothing to memory.
    /// </summary>
    [Fact]
    public void ALookupTheSlash48Refuses_LeavesNoWindowOfItsNetworkBehind()
    {
        var allowance = Allowance();
        for (var network = 0; network < 50; network++)
        {
            for (var i = 0; i < 20; i++)
            {
                Look(allowance, $"2001:db8:4:{network:x}::1", account: null);
            }
        }

        var windows = WindowCount(allowance);

        for (var network = 0; network < 25; network++)
        {
            Look(allowance, $"2001:db8:4:{0x100 + network:x}::1", account: null).OnWideLayer.Should().BeTrue();
        }

        WindowCount(allowance).Should().Be(windows, "a network the /48 refused leaves no window behind");
    }

    /// <summary>
    /// Review round (finding 5): windows end on the clock's monotonic count. A step back of the wall
    /// clock (a manual change, a time sync that steps) does not keep a full window alive.
    /// </summary>
    [Fact]
    public void AStepBackOfTheWallClock_DoesNotKeepAFullWindowAlive()
    {
        var clock = new SteppingClock();
        var allowance = Allowance(perNetwork: 2, clock: clock);
        Look(allowance, Office, account: null);
        Look(allowance, Office, account: null);
        Look(allowance, Office, account: null).IsAdmitted.Should().BeFalse("the window is full");

        clock.StepWallClock(TimeSpan.FromHours(-1));
        clock.Advance(TimeSpan.FromSeconds(61));

        Look(allowance, Office, account: null).IsAdmitted
            .Should().BeTrue("sixty-one seconds have passed, whatever the wall clock says");
    }

    /// <summary>
    /// Review round 2 (R2-1): a lookup named after its own window ended is not recorded, so it never
    /// stands over a later lookup of the same account. One /64, one account, a 60 s window: A takes
    /// the window's last place at 59.9 s and its read is slow; B takes a place in the next window at
    /// 60.5 s and is named at once; A is named at 61.9 s; the account signs in at 65 s and gives B's
    /// place back.
    /// </summary>
    [Fact]
    public void ALookupNamedAfterItsWindowEnded_IsNotRecorded_AndTheLaterOneStillGivesBack()
    {
        var clock = new SteppingClock();
        var allowance = Allowance(perNetwork: 2, clock: clock);
        Look(allowance, Office, account: null);

        clock.Advance(TimeSpan.FromSeconds(59.9));
        var (a, readOfA) = Admit(allowance, Office);
        a.IsAdmitted.Should().BeTrue("A takes the first window's last place");

        clock.Advance(TimeSpan.FromSeconds(0.6));
        Look(allowance, Office, Person1).IsAdmitted.Should().BeTrue("B, in the next window, named at once");

        clock.Advance(TimeSpan.FromSeconds(1.4));
        readOfA.AccountAsked(SignInProof.Account(Person1));
        WaitingLookups(allowance).Should().Be(1, "only B waits: A's window has ended, so A can give nothing back");

        clock.Advance(TimeSpan.FromSeconds(3.1));
        SignedIn(allowance, Office, Person1);

        Look(allowance, Office, account: null).IsAdmitted.Should().BeTrue();
        Look(allowance, Office, account: null).IsAdmitted.Should().BeTrue("the sign-in gave B's place back");
        Look(allowance, Office, account: null).IsAdmitted.Should().BeFalse("and the window holds two");
    }

    /// <summary>
    /// Review round 2 (R2-1): a sign-in that finds an ended lookup on top goes on to the lookup under
    /// it. After a change of the numbers, a lookup in the new, shorter window can stand over one in
    /// the old window that is still open: the sign-in gives that one back.
    /// </summary>
    [Fact]
    public void ASignIn_PassesOverAnEndedLookup_ToAnOpenOneUnderIt()
    {
        var clock = new SteppingClock();
        var window = 60;
        var allowance = new PasskeyLookupAllowance(() => 0, () => new FixedWindowBudget(2, window), clock);
        clock.Advance(TimeSpan.FromSeconds(5));
        Look(allowance, Office, account: null);
        Look(allowance, Office, Person1).IsAdmitted.Should().BeTrue("C fills the 60 s window, open until 65 s");

        // A reloaded file: the numbers change, the version does not.
        window = 10;
        clock.Advance(TimeSpan.FromSeconds(1));
        Look(allowance, Office, Person1).IsAdmitted.Should().BeTrue("D, in a 10 s window open until 16 s, waits over C");

        clock.Advance(TimeSpan.FromSeconds(14));
        SignedIn(allowance, Office, Person1);

        // The old numbers again: C's window is the open one.
        window = 60;
        Look(allowance, Office, account: null).IsAdmitted.Should().BeTrue("the sign-in passed over D and gave C's place back");
        Look(allowance, Office, account: null).IsAdmitted.Should().BeFalse();
    }

    /// <summary>
    /// Review round 2 (R2-3): what the allowance remembers is bounded. Once a window has passed, the
    /// next lookup sweeps every ended window and every lookup waiting in one, and only its own
    /// entries remain.
    /// </summary>
    [Fact]
    public void OnceAWindowHasPassed_TheNextLookupLeavesOnlyItsOwnEntries()
    {
        var clock = new SteppingClock();
        var allowance = Allowance(clock: clock);
        foreach (var network in new[] { "203.0.113.31", "203.0.113.32", "2001:db8:5:1::1", "2001:db8:5:2::1" })
        {
            Look(allowance, network, Person1);
            Look(allowance, network, Person2);
        }

        WindowCount(allowance).Should().Be(5, "four networks' windows, and the /48 two of them share");
        WaitingLookups(allowance).Should().Be(8);

        clock.Advance(TimeSpan.FromSeconds(61));
        Look(allowance, "198.51.100.33", account: null);

        WindowCount(allowance).Should().Be(1, "only the new lookup's window");
        WaitingLookups(allowance).Should().Be(0);
    }

    [Fact]
    public void ANewReadingOfTheNumbers_OpensWindowsSizedByIt()
    {
        var limit = 20;
        var allowance = new PasskeyLookupAllowance(() => 0, () => new FixedWindowBudget(limit, 60));
        for (var i = 0; i < 15; i++)
        {
            Look(allowance, "203.0.113.20", Person1);
        }

        // A reloaded file, or the database settings switched off: the number changes, the version does not.
        limit = 10;

        for (var i = 0; i < 10; i++)
        {
            Look(allowance, "203.0.113.20", Person1).IsAdmitted.Should().BeTrue("the new number sizes the window it is compared with");
        }

        Look(allowance, "203.0.113.20", Person1).IsAdmitted.Should().BeFalse("ten lookups fill an allowance of ten");
    }

    /// <summary>How many lookups wait for a sign-in, across every network and account.</summary>
    private static int WaitingLookups(PasskeyLookupAllowance allowance)
    {
        var asked = (IDictionary)typeof(PasskeyLookupAllowance).GetField("_asked", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(allowance)!;
        var count = 0;
        foreach (var latest in asked.Values)
        {
            for (var lookup = latest; lookup is not null; lookup = lookup.GetType().GetProperty("Earlier")!.GetValue(lookup))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>How many windows the allowance keeps, its networks' and their /48s'.</summary>
    private static int WindowCount(PasskeyLookupAllowance allowance) =>
        ((ICollection)typeof(PasskeyLookupAllowance).GetField("_windows", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(allowance)!).Count;

    /// <summary>
    /// A clock that stands still until a test moves it. Its monotonic count and its wall time move
    /// together, unless the test steps the wall clock alone.
    /// </summary>
    private sealed class SteppingClock : TimeProvider
    {
        private long _elapsedTicks;
        private DateTimeOffset _wall = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _wall;

        public override long GetTimestamp() => _elapsedTicks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <summary>Time passes: both clocks move.</summary>
        public void Advance(TimeSpan by)
        {
            _elapsedTicks += by.Ticks;
            _wall += by;
        }

        /// <summary>The wall clock alone jumps, and no time passes.</summary>
        public void StepWallClock(TimeSpan by) => _wall += by;
    }
}
