using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using Auth.Shared.RateLimiting;
using Auth_API.Common.RateLimiting;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-326 B1: one request's attempt as the allowance sees it. A success counts on its account once,
/// only when it gives a place back, and never after a refusal; a refusal names its window.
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
    public void ASuccessNamingAnAccount_CountsOnItOnce_InEitherOrder()
    {
        var account = Guid.NewGuid();
        for (var i = 0; i < 10; i++)
        {
            ISignInAllowance askedFirst = Attempt();
            askedFirst.AccountRefusal(account).Should().BeNull();
            askedFirst.SecretAccepted();
            askedFirst.SecretAccepted();

            ISignInAllowance markedFirst = Attempt();
            markedFirst.SecretAccepted();
            markedFirst.AccountRefusal(account).Should().BeNull();
        }

        ISignInAllowance twentyFirst = Attempt();
        twentyFirst.AccountRefusal(account).Should().NotBeNull("twenty successes, each counted once, fill the window");
    }

    [Fact]
    public void AFailedAttempt_CountsNothingOnItsAccount()
    {
        var account = Guid.NewGuid();
        for (var i = 0; i < 50; i++)
        {
            ISignInAllowance attempt = Attempt();
            attempt.AccountRefusal(account).Should().BeNull("a window fills only with successes");
        }
    }

    [Fact]
    public void WithoutAPlace_ASuccessCountsNothing_ButTheWindowIsStillAsked()
    {
        var account = Guid.NewGuid();
        for (var i = 0; i < 30; i++)
        {
            ISignInAllowance signedIn = new SignInAttemptContext(_accounts);
            signedIn.AccountRefusal(account).Should().BeNull();
            signedIn.SecretAccepted();
        }

        for (var i = 0; i < 20; i++)
        {
            ISignInAllowance attempt = Attempt();
            attempt.AccountRefusal(account).Should().BeNull();
            attempt.SecretAccepted();
        }

        ISignInAllowance proving = new SignInAttemptContext(_accounts);
        proving.AccountRefusal(account).Should().NotBeNull("a person proving themself again is refused by a full window too");
    }

    [Fact]
    public void AFullWindow_RefusesWithThePlaceholder_AndNamesTheAccountsWindow()
    {
        var account = Guid.NewGuid();
        for (var i = 0; i < 20; i++)
        {
            ISignInAllowance attempt = Attempt();
            attempt.SecretAccepted();
            attempt.AccountRefusal(account);
        }

        var refused = Attempt();
        ((ISignInAllowance)refused).AccountRefusal(account).Should().Be(UserErrors.AccountLockedUntil(null));
        ((ISignInAllowance)refused).SecretAccepted();

        refused.Refusal.Should().Be(new SignInRefusal("login/account", TimeSpan.FromSeconds(60)));
        refused.Succeeded.Should().BeTrue("the handler marked its right secret");
        refused.GivesItsPlaceBack.Should().BeFalse("refused as the limiter refuses, it keeps its place, or the same unspent secret could be sent again and again");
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
