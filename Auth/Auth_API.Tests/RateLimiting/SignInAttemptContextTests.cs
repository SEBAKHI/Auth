using Auth.Application.Interfaces;
using Auth.Shared.RateLimiting;
using Auth_API.Common.RateLimiting;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-326 B1: one request's attempt as the allowance sees it. A success that names an account takes
/// one success from that account's window, once, and only when it holds a place; past a full window
/// it keeps its place, and nothing refuses. The bot check's refusal names its layer.
/// </summary>
public sealed class SignInAttemptContextTests : IDisposable
{
    private readonly SignInFailureBudget _budget = new(() => 1, () => new FixedWindowBudget(20, 60));
    private readonly SignInAccountWindows _accounts = new(() => 1, () => new FixedWindowBudget(20, 60));

    public void Dispose()
    {
        _budget.Dispose();
        _accounts.Dispose();
    }

    private int _networks;

    /// <summary>An attempt holding a place, each from a network of its own, so no allowance fills here.</summary>
    private SignInAttemptContext Attempt()
    {
        var context = new SignInAttemptContext(_accounts);
        var admission = _budget.TryReserve(RateLimitAddress.Parse($"198.51.100.{++_networks}"), passedCheckExtends: false);
        admission.Reservation.Should().NotBeNull();
        context.Hold(admission);
        return context;
    }

    [Fact]
    public void ASuccessNamingAnAccount_TakesOneSuccessFromItsWindow_OncePerRequest()
    {
        var account = Guid.NewGuid();
        for (var i = 0; i < 20; i++)
        {
            var attempt = Attempt();
            ((ISignInAllowance)attempt).SecretAccepted(account);
            ((ISignInAllowance)attempt).SecretAccepted(account);
            attempt.GivesItsPlaceBack.Should().BeTrue("the window had room: one success taken per request, however often it marks");
        }

        var twentyFirst = Attempt();
        ((ISignInAllowance)twentyFirst).SecretAccepted(account);

        twentyFirst.Succeeded.Should().BeTrue("the secret was right, and the handler answers as it does");
        twentyFirst.Refusal.Should().BeNull("a full window refuses nobody");
        twentyFirst.GivesItsPlaceBack.Should().BeFalse("past the window, the success keeps its place: one failure of its network");
    }

    [Fact]
    public void AMarkThatNamesNoAccount_GivesItsPlaceBack_AndALaterMarkThatNamesOne_TakesFromItsWindow()
    {
        var account = Guid.NewGuid();
        for (var i = 0; i < 20; i++)
        {
            ISignInAllowance spent = Attempt();
            spent.SecretAccepted(account);
        }

        var unnamed = Attempt();
        ((ISignInAllowance)unnamed).SecretAccepted(provedAccount: null);
        unnamed.GivesItsPlaceBack.Should().BeTrue("a success that names no account gives its place back as before");

        // An emailed code matches before its account is known, then names it.
        var namedLater = Attempt();
        ((ISignInAllowance)namedLater).SecretAccepted(provedAccount: null);
        ((ISignInAllowance)namedLater).SecretAccepted(account);
        namedLater.GivesItsPlaceBack.Should().BeFalse("the account it named had no room left");
    }

    [Fact]
    public void AFailedAttempt_TakesNothingFromAnyWindow()
    {
        var account = Guid.NewGuid();
        for (var i = 0; i < 50; i++)
        {
            Attempt().GivesItsPlaceBack.Should().BeFalse("a failure never gives back");
        }

        for (var i = 0; i < 20; i++)
        {
            var success = Attempt();
            ((ISignInAllowance)success).SecretAccepted(account);
            success.GivesItsPlaceBack.Should().BeTrue("the failures took nothing from the account's window");
        }
    }

    [Fact]
    public void WithoutAPlace_ASuccessTakesNothingFromTheWindow()
    {
        var account = Guid.NewGuid();
        for (var i = 0; i < 30; i++)
        {
            // A signed-in person proving themself again: no place to give back, nothing taken.
            var signedIn = new SignInAttemptContext(_accounts);
            ((ISignInAllowance)signedIn).SecretAccepted(account);
            signedIn.Refusal.Should().BeNull();
        }

        for (var i = 0; i < 20; i++)
        {
            var attempt = Attempt();
            ((ISignInAllowance)attempt).SecretAccepted(account);
            attempt.GivesItsPlaceBack.Should().BeTrue("the signed-in proofs took nothing from the window");
        }
    }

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

        var context = new SignInAttemptContext(_accounts);
        context.Hold(_budget.TryReserve(RateLimitAddress.Parse("2001:db8:5:ff::1"), passedCheckExtends: true));
        ((ISignInAllowanceBotCheck)context).RequiresPassedCheck.Should().BeTrue();

        ((ISignInAllowanceBotCheck)context).Refuse();

        context.Refusal.Should().Be(new SignInRefusal("login/48", TimeSpan.FromSeconds(60)));
        context.GivesItsPlaceBack.Should().BeFalse();
    }

    [Fact]
    public void ABotCheckRefusal_NamesTheLayerThatAskedForIt()
    {
        var plain = new SignInAttemptContext(_accounts);
        ((ISignInAllowanceBotCheck)plain).RequiresPassedCheck.Should().BeFalse("a request the allowance did not admit asks nothing");

        var overNetwork = Attempt();
        ((ISignInAllowanceBotCheck)overNetwork).Refuse();
        overNetwork.Refusal.Should().Be(new SignInRefusal("login", TimeSpan.FromSeconds(60)));
    }
}
