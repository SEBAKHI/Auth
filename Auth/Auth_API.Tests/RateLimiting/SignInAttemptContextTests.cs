using Auth.Application.Interfaces;
using Auth.Shared.RateLimiting;
using Auth_API.Common.RateLimiting;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-326 B1: one request's attempt as the allowance sees it. A success takes one success from the
/// window of what it proved, once, and only when it holds a place; past a full window it keeps its
/// place, and nothing refuses (deviation 470 (b)). Above the allowance, an attempt that does not
/// succeed keeps its place only when the bot check asked its provider (deviation 471 (b)). The bot
/// check's refusal names its layer.
/// </summary>
public sealed class SignInAttemptContextTests : IDisposable
{
    private readonly SignInFailureBudget _budget = new(() => 1, () => new FixedWindowBudget(20, 60));
    private readonly SignInSuccessWindows _successes = new(() => 1, () => new FixedWindowBudget(20, 60));
    private readonly PasskeyLookupAllowance _lookups = new(() => 1, () => new FixedWindowBudget(20, 60));

    public void Dispose()
    {
        _budget.Dispose();
        _successes.Dispose();
    }

    private int _networks;

    /// <summary>An attempt holding a place, each from a network of its own, so no allowance fills here.</summary>
    private SignInAttemptContext Attempt()
    {
        var context = new SignInAttemptContext(_successes, _lookups);
        var admission = _budget.TryReserve(RateLimitAddress.Parse($"198.51.100.{++_networks}"), passedCheckExtends: false);
        admission.Reservation.Should().NotBeNull();
        context.Hold(admission);
        return context;
    }

    /// <summary>An attempt in the second allowance: its network has failed its allowance, and a passed check may carry it.</summary>
    private SignInAttemptContext AttemptAboveTheAllowance()
    {
        var network = RateLimitAddress.Parse($"198.51.100.{++_networks}");
        for (var i = 0; i < 20; i++)
        {
            using var place = _budget.TryReserve(network, passedCheckExtends: true).Reservation!;
            place.Failed();
        }

        var context = new SignInAttemptContext(_successes, _lookups);
        context.Hold(_budget.TryReserve(network, passedCheckExtends: true));
        ((ISignInAllowanceBotCheck)context).RequiresPassedCheck.Should().BeTrue();
        return context;
    }

    private static void Mark(SignInAttemptContext attempt, SignInProof proved) => ((ISignInAllowance)attempt).SecretAccepted(proved);

    [Fact]
    public void ASuccess_TakesOneSuccessFromItsWindow_OncePerRequest()
    {
        var account = SignInProof.Account(Guid.NewGuid());
        for (var i = 0; i < 20; i++)
        {
            var attempt = Attempt();
            Mark(attempt, account);
            Mark(attempt, account);
            attempt.GivesItsPlaceBack.Should().BeTrue("the window had room: one success taken per request, however often it marks");
            attempt.KeepsItsPlace.Should().BeFalse();
        }

        var twentyFirst = Attempt();
        Mark(twentyFirst, account);

        twentyFirst.Succeeded.Should().BeTrue("the secret was right, and the handler answers as it does");
        twentyFirst.Refusal.Should().BeNull("a full window refuses nobody");
        twentyFirst.GivesItsPlaceBack.Should().BeFalse("past the window, the success keeps its place: one failure of its network");
        twentyFirst.KeepsItsPlace.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(EachKind))]
    public void EachKind_HasAWindowOfItsOwn_PerId(Func<Guid, SignInProof> kind)
    {
        var id = Guid.NewGuid();
        for (var i = 0; i < 20; i++)
        {
            var attempt = Attempt();
            Mark(attempt, kind(id));
            attempt.GivesItsPlaceBack.Should().BeTrue();
        }

        var twentyFirst = Attempt();
        Mark(twentyFirst, kind(id));
        twentyFirst.GivesItsPlaceBack.Should().BeFalse("the twenty-first success of the same secret keeps its place");

        var another = Attempt();
        Mark(another, kind(Guid.NewGuid()));
        another.GivesItsPlaceBack.Should().BeTrue("another secret of the same kind has its own window");
    }

    /// <summary>The four kinds, each from a Guid, so one test runs them all.</summary>
    public static TheoryData<Func<Guid, SignInProof>> EachKind => new()
    {
        SignInProof.Account,
        SignInProof.Invitation,
        SignInProof.EmailCode,
        id => SignInProof.ProviderIdentity("google", id.ToString("N")),
    };

    [Fact]
    public void KindsNeverShareAWindow_EvenForOneId()
    {
        var id = Guid.NewGuid();
        for (var i = 0; i < 20; i++)
        {
            Mark(Attempt(), SignInProof.Invitation(id));
        }

        foreach (var other in new[] { SignInProof.Account(id), SignInProof.EmailCode(id), SignInProof.ProviderIdentity("google", id.ToString("D")) })
        {
            var attempt = Attempt();
            Mark(attempt, other);
            attempt.GivesItsPlaceBack.Should().BeTrue($"{other.Key} is not the invitation's window");
        }
    }

    [Fact]
    public void TheWindowsKey_IsTheVersionTheKindAndTheId_Only()
    {
        var id = Guid.Parse("4b0c8a3e-2f1d-4c5e-9a7b-6d8e0f1a2b3c");

        _successes.KeyOf(SignInProof.Account(id)).Should().Be("v1:account:4b0c8a3e-2f1d-4c5e-9a7b-6d8e0f1a2b3c");
        _successes.KeyOf(SignInProof.Invitation(id)).Should().Be("v1:invitation:4b0c8a3e-2f1d-4c5e-9a7b-6d8e0f1a2b3c");
        _successes.KeyOf(SignInProof.EmailCode(id)).Should().Be("v1:email-code:4b0c8a3e-2f1d-4c5e-9a7b-6d8e0f1a2b3c");
        _successes.KeyOf(SignInProof.ProviderIdentity("Google", "108234567890")).Should().Be("v1:provider:google:108234567890",
            "the provider's name in one spelling, the person's subject id as the provider wrote it");
    }

    [Fact]
    public void TheFirstMarkTakes_ALaterMarkOfTheSameRequestTakesNothing()
    {
        var account = SignInProof.Account(Guid.NewGuid());
        for (var i = 0; i < 20; i++)
        {
            Mark(Attempt(), account);
        }

        var invitation = SignInProof.Invitation(Guid.NewGuid());
        var attempt = Attempt();
        Mark(attempt, invitation);
        Mark(attempt, account);

        attempt.GivesItsPlaceBack.Should().BeTrue("the first mark's window had room; the full one was never asked");
        for (var i = 0; i < 19; i++)
        {
            var next = Attempt();
            Mark(next, invitation);
            next.GivesItsPlaceBack.Should().BeTrue();
        }

        var twentyFirst = Attempt();
        Mark(twentyFirst, invitation);
        twentyFirst.GivesItsPlaceBack.Should().BeFalse("the first mark took one, and only one, from the invitation's window");
    }

    [Fact]
    public void AMarkOfNothing_IsAProgrammingError()
    {
        var attempt = Attempt();

        var marking = () => ((ISignInAllowance)attempt).SecretAccepted(null!);

        marking.Should().Throw<ArgumentNullException>("every success names the window it takes from");
        attempt.Succeeded.Should().BeFalse();
    }

    [Fact]
    public void AFailedAttempt_TakesNothingFromAnyWindow()
    {
        var account = SignInProof.Account(Guid.NewGuid());
        for (var i = 0; i < 50; i++)
        {
            var failed = Attempt();
            failed.GivesItsPlaceBack.Should().BeFalse("a failure never gives back");
            failed.KeepsItsPlace.Should().BeTrue("within the allowance, a failure always counts");
        }

        for (var i = 0; i < 20; i++)
        {
            var success = Attempt();
            Mark(success, account);
            success.GivesItsPlaceBack.Should().BeTrue("the failures took nothing from the account's window");
        }
    }

    [Fact]
    public void WithoutAPlace_ASuccessTakesNothingFromTheWindow()
    {
        var account = SignInProof.Account(Guid.NewGuid());
        for (var i = 0; i < 30; i++)
        {
            // A signed-in person proving themself again: no place to give back, nothing taken.
            var signedIn = new SignInAttemptContext(_successes, _lookups);
            Mark(signedIn, account);
            signedIn.Refusal.Should().BeNull();
        }

        for (var i = 0; i < 20; i++)
        {
            var attempt = Attempt();
            Mark(attempt, account);
            attempt.GivesItsPlaceBack.Should().BeTrue("the signed-in proofs took nothing from the window");
        }
    }

    #region OI-329 Q4: a refusal of the Argon2id gate checked nothing

    /// <summary>
    /// A request the Argon2id gate refused before its handler ran gives its place back uncounted, within the allowance
    /// and above it, the provider asked or not: nothing was guessed. It takes nothing from any window.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the refusal keeping its place as a failure.</remarks>
    [Fact]
    public void ARequestTheGateRefused_GivesItsPlaceBackUncounted_WithinTheAllowanceAndAboveIt()
    {
        var within = Attempt();
        var above = AttemptAboveTheAllowance();
        ((ISignInAllowanceBotCheck)above).ProviderAsked();

        within.NothingChecked();
        above.NothingChecked();

        within.KeepsItsPlace.Should().BeFalse("within the allowance, only a guess counts, and none was made");
        above.KeepsItsPlace.Should().BeFalse("above it too, the provider asked or not");
        within.GivesItsPlaceBack.Should().BeFalse("it marked no success, so it takes nothing from any window");
        within.Refusal.Should().BeNull("the gate's refusal is answered by its own source, not the bot check's");
    }

    #endregion

    #region Deviation 471 (b): above the allowance, only what the provider was asked about counts

    [Fact]
    public void AboveTheAllowance_ARefusalWhoseTokenNoProviderSaw_GetsItsPlaceBack()
    {
        var attempt = AttemptAboveTheAllowance();

        ((ISignInAllowanceBotCheck)attempt).Refuse();

        attempt.GivesItsPlaceBack.Should().BeFalse("it was refused");
        attempt.KeepsItsPlace.Should().BeFalse("no token was put to the provider: it costs its network nothing");
    }

    [Fact]
    public void AboveTheAllowance_ARefusalWhoseTokenTheProviderRefused_KeepsItsPlace()
    {
        var attempt = AttemptAboveTheAllowance();

        ((ISignInAllowanceBotCheck)attempt).ProviderAsked();
        ((ISignInAllowanceBotCheck)attempt).Refuse();

        attempt.KeepsItsPlace.Should().BeTrue("the provider was asked: every such question counts, so the questions stay bounded per network");
    }

    [Fact]
    public void AboveTheAllowance_APassedCheckAndAWrongSecret_KeepsItsPlace_AndARightOne_GivesItBack()
    {
        var wrong = AttemptAboveTheAllowance();
        ((ISignInAllowanceBotCheck)wrong).ProviderAsked();
        wrong.KeepsItsPlace.Should().BeTrue("a guess carried by a passed check counts");

        var right = AttemptAboveTheAllowance();
        ((ISignInAllowanceBotCheck)right).ProviderAsked();
        Mark(right, SignInProof.Account(Guid.NewGuid()));
        right.GivesItsPlaceBack.Should().BeTrue();
        right.KeepsItsPlace.Should().BeFalse();
    }

    [Fact]
    public void WithinTheAllowance_AFailureCounts_WhetherOrNotTheProviderWasAsked()
    {
        var unasked = Attempt();
        unasked.KeepsItsPlace.Should().BeTrue();

        var asked = Attempt();
        ((ISignInAllowanceBotCheck)asked).ProviderAsked();
        asked.KeepsItsPlace.Should().BeTrue();
    }

    #endregion

    [Fact]
    public void ABotCheckRefusal_OverTheSlash48Alone_NamesTheLayer()
    {
        for (var network = 0; network < 50; network++)
        {
            for (var i = 0; i < 20; i++)
            {
                using var place = _budget.TryReserve(RateLimitAddress.Parse($"2001:db8:5:{network:x}::1"), passedCheckExtends: true).Reservation!;
                place.Failed();
            }
        }

        var context = new SignInAttemptContext(_successes, _lookups);
        context.Hold(_budget.TryReserve(RateLimitAddress.Parse("2001:db8:5:ff::1"), passedCheckExtends: true));
        ((ISignInAllowanceBotCheck)context).RequiresPassedCheck.Should().BeTrue();

        ((ISignInAllowanceBotCheck)context).Refuse();

        context.Refusal.Should().Be(new SignInRefusal("login/48", TimeSpan.FromSeconds(60)));
        context.GivesItsPlaceBack.Should().BeFalse();
    }

    [Fact]
    public void ABotCheckRefusal_NamesTheLayerThatAskedForIt()
    {
        var plain = new SignInAttemptContext(_successes, _lookups);
        ((ISignInAllowanceBotCheck)plain).RequiresPassedCheck.Should().BeFalse("a request the allowance did not admit asks nothing");

        var overNetwork = Attempt();
        ((ISignInAllowanceBotCheck)overNetwork).Refuse();
        overNetwork.Refusal.Should().Be(new SignInRefusal("login", TimeSpan.FromSeconds(60)));
    }
}
