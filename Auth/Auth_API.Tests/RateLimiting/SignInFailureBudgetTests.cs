using Auth.Shared.RateLimiting;
using Auth_API.Common.RateLimiting;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-326 B1: the sign-in failure allowance on its own. Twenty a minute per network, fifty times
/// that per /48, the attempts running always counted, and twice the allowance for an attempt a
/// passed bot check may carry. Defaults of the login policy; the window never turns within a test.
/// </summary>
public sealed class SignInFailureBudgetTests : IDisposable
{
    private const int Allowance = 20;

    private readonly SignInFailureBudget _budget = new(() => 7, () => new FixedWindowBudget(Allowance, 3600));

    public void Dispose() => _budget.Dispose();

    private static RateLimitAddress Network(string address) => RateLimitAddress.Parse(address);

    /// <summary>One attempt that ends as <paramref name="succeeded"/> says; the admission it got.</summary>
    private SignInAdmission Attempt(string address, bool succeeded, bool passedCheckExtends = false)
    {
        var admission = _budget.TryReserve(Network(address), passedCheckExtends);
        if (admission.Reservation is { } place)
        {
            if (!succeeded)
            {
                place.Failed();
            }

            place.Dispose();
        }

        return admission;
    }

    [Fact]
    public void Successes_GiveTheirPlaceBack_ThenTwentyFailures_FillTheAllowance()
    {
        for (var i = 0; i < 100; i++)
        {
            Attempt("203.0.113.7", succeeded: true).Reservation.Should().NotBeNull("a success spends nothing");
        }

        for (var i = 0; i < Allowance; i++)
        {
            var admission = Attempt("203.0.113.7", succeeded: false);
            admission.Reservation.Should().NotBeNull();
            admission.RequiresPassedCheck.Should().BeFalse();
        }

        var refused = Attempt("203.0.113.7", succeeded: false);
        refused.Reservation.Should().BeNull("twenty failures fill the window");
        refused.OnWideLayer.Should().BeFalse("an IPv4 address has no second layer");
        refused.RetryAfter.Should().Be(TimeSpan.FromSeconds(3600), "the wait is the window's length");
    }

    /// <summary>T-B2 on the budget: a place is held from arrival, so attempts running count even before any failure.</summary>
    [Fact]
    public void AttemptsRunning_FillTheAllowance_BeforeAnyFailure()
    {
        var running = Enumerable.Range(0, Allowance)
            .Select(_ => _budget.TryReserve(Network("203.0.113.7"), passedCheckExtends: false))
            .ToList();
        running.Should().OnlyContain(admission => admission.Reservation != null);

        _budget.TryReserve(Network("203.0.113.7"), passedCheckExtends: false).Reservation
            .Should().BeNull("twenty running fill it, though none has failed yet");

        running[0].Reservation!.Dispose();
        _budget.TryReserve(Network("203.0.113.7"), passedCheckExtends: false).Reservation
            .Should().NotBeNull("an attempt that ended without failing gave its place back");
    }

    [Fact]
    public void APlace_IsReleasedOnce_HoweverOftenItIsDisposed()
    {
        var place = _budget.TryReserve(Network("203.0.113.7"), passedCheckExtends: false).Reservation!;
        place.Dispose();
        place.Dispose();

        Enumerable.Range(0, Allowance)
            .Select(_ => _budget.TryReserve(Network("203.0.113.7"), passedCheckExtends: false).Reservation)
            .Should().OnlyContain(reservation => reservation != null, "a second dispose released nobody else's place");
        _budget.TryReserve(Network("203.0.113.7"), passedCheckExtends: false).Reservation.Should().BeNull();
    }

    /// <summary>T-B4 on the budget: above the allowance, up to twice it, only where a passed check may carry the attempt.</summary>
    [Fact]
    public void AboveTheAllowance_APassedCheckMayCarryTheAttempt_UpToTwice()
    {
        for (var i = 0; i < Allowance; i++)
        {
            Attempt("203.0.113.7", succeeded: false, passedCheckExtends: true).RequiresPassedCheck.Should().BeFalse();
        }

        Attempt("203.0.113.7", succeeded: false, passedCheckExtends: false).Reservation
            .Should().BeNull("where no check runs, the allowance ends at its number");

        for (var i = 0; i < Allowance; i++)
        {
            var admission = Attempt("203.0.113.7", succeeded: false, passedCheckExtends: true);
            admission.Reservation.Should().NotBeNull();
            admission.RequiresPassedCheck.Should().BeTrue("above the allowance only a passed check carries it");
            admission.OnWideLayer.Should().BeFalse();
        }

        Attempt("203.0.113.7", succeeded: false, passedCheckExtends: true).Reservation
            .Should().BeNull("twice the allowance refuses everyone");
    }

    /// <summary>T-B6: the /48 holds fifty allowances, its failures and attempts running summed over every /64 in it.</summary>
    [Fact]
    public void ASlash48_FullOfFailuresAndRunningAttempts_RefusesEveryNetworkInIt()
    {
        for (var network = 0; network < 49; network++)
        {
            for (var i = 0; i < Allowance; i++)
            {
                Attempt($"2001:db8:7:{network:x}::1", succeeded: false).Reservation.Should().NotBeNull();
            }
        }

        // The fiftieth network's twenty attempts still running: with the failures, the /48 is full.
        var running = Enumerable.Range(0, Allowance)
            .Select(i => _budget.TryReserve(Network($"2001:db8:7:31::{i + 1:x}"), passedCheckExtends: false))
            .ToList();
        running.Should().OnlyContain(admission => admission.Reservation != null, "each /64 reads its own window, and this one is empty");

        var refused = _budget.TryReserve(Network("2001:db8:7:ff::1"), passedCheckExtends: false);
        refused.Reservation.Should().BeNull("a thousand failures and attempts running fill the /48");
        refused.OnWideLayer.Should().BeTrue("the /48 refused, not the network's own window");

        _budget.TryReserve(Network("2001:db8:8::1"), passedCheckExtends: false).Reservation
            .Should().NotBeNull("another /48 has its own");

        running[0].Reservation!.Dispose();
        _budget.TryReserve(Network("2001:db8:7:ff::1"), passedCheckExtends: false).Reservation
            .Should().NotBeNull("a running attempt that ended without failing gave its place back in the /48 too");
    }

    /// <summary>T-B6: a /64 that has not failed is not refused by its own window when a neighbour fills its own.</summary>
    [Fact]
    public void EachSlash64_ReadsItsOwnWindow()
    {
        for (var i = 0; i < Allowance; i++)
        {
            Attempt("2001:db8:7:1::1", succeeded: false);
        }

        Attempt("2001:db8:7:1::2", succeeded: false).Reservation.Should().BeNull("the same /64, the same window");

        var neighbour = Attempt("2001:db8:7:2::1", succeeded: false, passedCheckExtends: true);
        neighbour.Reservation.Should().NotBeNull();
        neighbour.RequiresPassedCheck.Should().BeFalse("its own window is empty, and the /48 far from full");
    }

    [Fact]
    public void ASlash48AboveItsAllowance_AsksAPassedCheck_AndSaysTheLayerDecided()
    {
        for (var network = 0; network < 50; network++)
        {
            for (var i = 0; i < Allowance; i++)
            {
                Attempt($"2001:db8:9:{network:x}::1", succeeded: false, passedCheckExtends: true);
            }
        }

        var admission = Attempt("2001:db8:9:ff::1", succeeded: false, passedCheckExtends: true);
        admission.Reservation.Should().NotBeNull();
        admission.RequiresPassedCheck.Should().BeTrue("the /48 is above its allowance");
        admission.OnWideLayer.Should().BeTrue("only the /48 is: a refusal names it");
    }

    [Fact]
    public void TheMarkedAdmission_IsTheOneThePolicyReads_AndItsPartition_RefusesWithTheWait()
    {
        for (var i = 0; i < Allowance; i++)
        {
            Attempt("198.51.100.4", succeeded: false);
        }

        var refused = _budget.TryReserve(Network("198.51.100.4"), passedCheckExtends: false);
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        SignInAdmission.Of(context).Should().BeNull("an unmarked request is not a sign-in attempt");
        refused.MarkOn(context);
        SignInAdmission.Of(context).Should().BeSameAs(refused);

        var partition = refused.Partition(7);
        using var limiter = partition.Factory(partition.PartitionKey);
        using var lease = limiter.AttemptAcquire();
        lease.IsAcquired.Should().BeFalse();
        lease.TryGetMetadata(System.Threading.RateLimiting.MetadataName.RetryAfter, out var wait).Should().BeTrue();
        wait.Should().Be(TimeSpan.FromSeconds(3600));
        RateLimitWideLayer.Refused(lease).Should().BeFalse();
        partition.PartitionKey.Should().StartWith("v7|", "the key carries the settings version, and no address spells it");
    }

    #region One reading of the allowance per reservation (the review's F3, from the correctness lens's probes)

    [Fact]
    public void RaisingTheNumber_WithoutAVersionBump_StillAdmitsANetworkThatHasNotFailed()
    {
        var limit = 20;
        using var budget = new SignInFailureBudget(() => 3, () => new FixedWindowBudget(limit, 3600));
        budget.TryReserve(Network("203.0.113.7"), passedCheckExtends: false).Reservation!.Dispose();

        // A reloaded file, or the database settings switched off: the number changes, the version does not.
        limit = 40;

        budget.TryReserve(Network("203.0.113.7"), passedCheckExtends: false).Reservation
            .Should().NotBeNull("the network has no failure in its window");
    }

    [Fact]
    public void LoweringTheNumber_WithoutAVersionBump_RefusesAtTheNewNumber()
    {
        var limit = 20;
        using var budget = new SignInFailureBudget(() => 3, () => new FixedWindowBudget(limit, 3600));
        using (var first = budget.TryReserve(Network("203.0.113.8"), passedCheckExtends: false).Reservation!)
        {
            first.Failed();
        }

        limit = 10;
        var admitted = 0;
        while (admitted < 100 && budget.TryReserve(Network("203.0.113.8"), passedCheckExtends: false).Reservation is { } next)
        {
            next.Failed();
            next.Dispose();
            admitted++;
        }

        admitted.Should().Be(10, "the new number sizes the window it is compared with: ten failures fill an allowance of ten");
    }

    #endregion
}
