using System.Threading.RateLimiting;
using Auth.Shared.RateLimiting;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// T-A2 (OI-326, Q5): an IPv6 network counts on its /64 and on its /48, at fifty times the
/// policy's number, and goes on only when both have room. IPv4 has no second layer. Partitioned
/// the way every policy in both hosts partitions, through <see cref="RateLimitSubject.FixedWindow"/>.
/// </summary>
public sealed class RateLimitWideLayerTests : IDisposable
{
    private const int Permits = 2;

    private readonly RateLimitWideLayer _wide = new();
    private readonly PartitionedRateLimiter<string> _limiter;

    public RateLimitWideLayerTests()
    {
        // An hour's window: nothing is replenished while a test runs.
        _limiter = Limiter(_wide, "policy", Permits, TimeSpan.FromHours(1));
    }

    public void Dispose()
    {
        _limiter.Dispose();
        _wide.Dispose();
    }

    private static PartitionedRateLimiter<string> Limiter(RateLimitWideLayer wide, string scope, int permits, TimeSpan window) =>
        PartitionedRateLimiter.Create<string, string>(address =>
            RateLimitSubject.Address(RateLimitAddress.Parse(address)).FixedWindow("v0:", wide, scope, () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits,
                Window = window,
                QueueLimit = 0
            }));

    /// <summary>The n-th /64 of 2001:db8:1::/48.</summary>
    private static string InOneSlash48(int n) => $"2001:db8:1:{n:x}::7";

    private bool Admitted(string address)
    {
        using var lease = _limiter.AttemptAcquire(address);
        return lease.IsAcquired;
    }

    [Fact]
    public void TheSlash64sOfOneSlash48_ShareItsBucket_AtFiftyTimesThePolicysNumber()
    {
        RateLimitWideLayer.Factor.Should().Be(50);

        // Fifty /64s spend their own share each: the /48's hundred.
        var admitted = Enumerable.Range(0, 50).Sum(n => Enumerable.Range(0, Permits).Count(_ => Admitted(InOneSlash48(n))));
        admitted.Should().Be(Permits * RateLimitWideLayer.Factor);

        Admitted(InOneSlash48(50)).Should().BeFalse("the fifty-first /64 has its own share, but its /48 has none left");
        Admitted("2001:db8:2:1::7").Should().BeTrue("another /48 has its own bucket");
    }

    [Fact]
    public void ASlash64_KeepsItsOwnShareUnderItsSlash48()
    {
        Admitted(InOneSlash48(1)).Should().BeTrue();
        Admitted(InOneSlash48(1)).Should().BeTrue();
        Admitted(InOneSlash48(1)).Should().BeFalse("the /64 spent its own share; the /48 still has room");
        Admitted("2001:db8:1:1::8").Should().BeFalse("another address of the same /64 is the same bucket");
    }

    [Fact]
    public void ASlash64ThatIsRefused_NeverSpendsItsSlash48()
    {
        // One /64 sends far more than its share: every refused request stops at its own bucket.
        var first = Enumerable.Range(0, 500).Count(_ => Admitted(InOneSlash48(0)));
        first.Should().Be(Permits);

        // So the other forty-nine still find the /48's whole remainder.
        var others = Enumerable.Range(1, 49).Sum(n => Enumerable.Range(0, Permits).Count(_ => Admitted(InOneSlash48(n))));
        others.Should().Be(Permits * 49);
    }

    [Fact]
    public void IPv4_HasNoSecondLayer()
    {
        // Sixty addresses of one /24, in both forms, each with its own share and nothing shared.
        var admitted = Enumerable.Range(1, 60).Sum(n =>
            Enumerable.Range(0, Permits).Count(_ => Admitted($"203.0.113.{n}"))
            + Enumerable.Range(0, Permits).Count(_ => Admitted($"::ffff:198.51.100.{n}")));

        admitted.Should().Be(60 * 2 * Permits);
    }

    [Fact]
    public void ARefusalByTheSlash48_SaysHowLongToWait()
    {
        for (var n = 0; n < 50; n++)
        {
            for (var i = 0; i < Permits; i++)
            {
                Admitted(InOneSlash48(n)).Should().BeTrue();
            }
        }

        var refusedAddress = InOneSlash48(50);
        _limiter.GetStatistics(refusedAddress)!.CurrentAvailablePermits.Should().Be(0, "a layer with no room leaves the network none");

        using (var refused = _limiter.AttemptAcquire(refusedAddress))
        {
            refused.IsAcquired.Should().BeFalse();
            refused.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter).Should().BeTrue("OnRejected reads the wait from the lease");
            retryAfter.Should().Be(TimeSpan.FromHours(1), "the /48 keeps the policy's own window");
            RateLimitWideLayer.Refused(refused).Should().BeTrue("the refusal names its layer, for the log");
        }

        using (var first = _limiter.AttemptAcquire("2001:db8:3:1::7"))
        using (var second = _limiter.AttemptAcquire("2001:db8:3:1::7"))
        using (var third = _limiter.AttemptAcquire("2001:db8:3:1::7"))
        {
            first.IsAcquired.Should().BeTrue();
            second.IsAcquired.Should().BeTrue();
            third.IsAcquired.Should().BeFalse("another /48, whose /64 spent its own share");
            RateLimitWideLayer.Refused(third).Should().BeFalse("a refusal by the network's own bucket is not the /48's");
        }

        Admitted(refusedAddress).Should().BeFalse("the /48 stays spent until its window ends");
        Admitted("2001:db8:2:1::7").Should().BeTrue("another /48 is untouched");
    }

    /// <summary>
    /// The framework tries, then waits, when a limiter refuses: neither may spend the refused
    /// network's own window, or it would stay refused after its /48 recovered.
    /// </summary>
    [Fact]
    public async Task ARefusalByTheSlash48_SpendsNothingFromTheRefusedSlash64()
    {
        for (var n = 0; n < 50; n++)
        {
            for (var i = 0; i < Permits; i++)
            {
                Admitted(InOneSlash48(n)).Should().BeTrue();
            }
        }

        var refusedAddress = InOneSlash48(50);
        using (var tried = _limiter.AttemptAcquire(refusedAddress))
        using (var waited = await _limiter.AcquireAsync(refusedAddress))
        {
            tried.IsAcquired.Should().BeFalse();
            waited.IsAcquired.Should().BeFalse();
        }

        _limiter.GetStatistics(refusedAddress)!.TotalSuccessfulLeases.Should().Be(0, "the /64's own window was never spent");
    }

    [Fact]
    public async Task AcquireAsync_GoesThroughBothLayers_AsAttemptAcquireDoes()
    {
        for (var n = 0; n < 50; n++)
        {
            using var lease = await _limiter.AcquireAsync(InOneSlash48(n), Permits);
            lease.IsAcquired.Should().BeTrue();
        }

        using var refused = await _limiter.AcquireAsync(InOneSlash48(50));
        refused.IsAcquired.Should().BeFalse("the /48 is spent, and it queues nothing");
        refused.TryGetMetadata(MetadataName.RetryAfter, out _).Should().BeTrue();
    }

    /// <summary>
    /// F3: a bucket with a queue (the gateway's global and api buckets) keeps it for an IPv6
    /// network: a request past the /64's share waits in the /64's queue, of the policy's size, and
    /// goes on when the window opens again. The window is long enough that it cannot open between
    /// two statements of the test, and short enough to wait for.
    /// </summary>
    [Fact]
    public async Task AQueuedRequest_WaitsInTheSlash64sQueue_AndGoesOnWhenItsWindowOpens()
    {
        using var wide = new RateLimitWideLayer();
        using var limiter = PartitionedRateLimiter.Create<string, string>(address =>
            RateLimitSubject.Address(RateLimitAddress.Parse(address)).FixedWindow("v0:", wide, "queued", () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 1,
                Window = TimeSpan.FromSeconds(2),
                QueueLimit = 1,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            }));
        const string address = "2001:db8:e:1::7";

        using (var first = await limiter.AcquireAsync(address))
        {
            first.IsAcquired.Should().BeTrue();
        }

        var queued = limiter.AcquireAsync(address).AsTask();
        queued.IsCompleted.Should().BeFalse("the /64 spent its share: the request waits in its queue");
        limiter.GetStatistics(address)!.CurrentQueuedCount.Should().Be(1);

        using (var overflow = await limiter.AcquireAsync(address))
        {
            overflow.IsAcquired.Should().BeFalse("the queue holds one, the policy's size");
        }

        using var admitted = await queued.WaitAsync(TimeSpan.FromSeconds(10));
        admitted.IsAcquired.Should().BeTrue("the window opened again, and the /48 had room");
    }

    /// <summary>
    /// The cost the layered window documents: a /48 that has room when asked, but not for the
    /// whole request, refuses it after the /64 granted it. The /64's permits are spent and the
    /// /48's are not; the refusal still names its layer and says how long to wait.
    /// </summary>
    [Fact]
    public void ASlash48WithRoomForLessThanTheRequest_RefusesIt_AfterItsSlash64GrantedIt()
    {
        // Ninety-nine of the /48's hundred permits: one is left.
        for (var n = 0; n < 49; n++)
        {
            for (var i = 0; i < Permits; i++)
            {
                Admitted(InOneSlash48(n)).Should().BeTrue();
            }
        }

        Admitted(InOneSlash48(49)).Should().BeTrue();

        var address = InOneSlash48(50);
        using (var refused = _limiter.AttemptAcquire(address, Permits))
        {
            refused.IsAcquired.Should().BeFalse("the /48 has one permit left, and the request asks for two");
            RateLimitWideLayer.Refused(refused).Should().BeTrue();
            refused.MetadataNames.Should().Contain(MetadataName.RetryAfter.Name);
            refused.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter).Should().BeTrue();
            retryAfter.Should().Be(TimeSpan.FromHours(1));
        }

        _limiter.GetStatistics(address)!.TotalSuccessfulLeases.Should().Be(1,
            "the /64 granted the request before the /48 refused it");
        Admitted(InOneSlash48(49)).Should().BeTrue("the /48's last permit was not spent");
    }

    /// <summary>
    /// An admitted request holds a lease from each layer. Both windows name the wait they can
    /// carry, so the pair names it once, and an admitted request carries none.
    /// </summary>
    [Fact]
    public void AnAdmittedRequest_HoldsBothLayers_AndCarriesNoWait()
    {
        using var lease = _limiter.AttemptAcquire(InOneSlash48(7));

        lease.IsAcquired.Should().BeTrue();
        lease.MetadataNames.Should().Equal(MetadataName.RetryAfter.Name);
        lease.TryGetMetadata(MetadataName.RetryAfter, out _).Should().BeFalse();
        RateLimitWideLayer.Refused(lease).Should().BeFalse();
    }

    /// <summary>
    /// The partitioned limiter that holds a layered window replenishes it, as it does the
    /// framework's own windows: the window runs no timer of its own, and says so.
    /// </summary>
    [Fact]
    public void TheLayeredWindow_IsReplenishedByItsHolder_EveryWindow()
    {
        var partition = RateLimitSubject.Address(RateLimitAddress.Parse("2001:db8:5:1::7")).FixedWindow("v0:", _wide, "policy",
            () => new FixedWindowRateLimiterOptions { PermitLimit = Permits, Window = TimeSpan.FromHours(1), QueueLimit = 0 });
        using var limiter = partition.Factory(partition.PartitionKey);

        var window = limiter.Should().BeAssignableTo<ReplenishingRateLimiter>().Subject;
        window.IsAutoReplenishing.Should().BeFalse("the holder replenishes it");
        window.ReplenishmentPeriod.Should().Be(TimeSpan.FromHours(1));
    }

    [Fact]
    public void EachScope_HasItsOwnSlash48Buckets()
    {
        using var other = Limiter(_wide, "another-policy", Permits, TimeSpan.FromHours(1));
        for (var n = 0; n < 50; n++)
        {
            for (var i = 0; i < Permits; i++)
            {
                Admitted(InOneSlash48(n)).Should().BeTrue();
            }
        }

        using var lease = other.AttemptAcquire(InOneSlash48(50));
        lease.IsAcquired.Should().BeTrue("one policy's /48 is not another's");
    }

    /// <summary>
    /// The layered window carries no timer: the partitioned limiter that holds it replenishes it,
    /// as it does the framework's own windows. Were it not replenished, a network refused once
    /// would be refused for good.
    /// </summary>
    [Fact]
    public async Task TheLayeredWindow_IsReplenished_WhenItsWindowEnds()
    {
        using var wide = new RateLimitWideLayer();
        using var limiter = Limiter(wide, "policy", permits: 1, TimeSpan.FromMilliseconds(300));
        const string address = "2001:db8:9:1::7";

        using (var first = limiter.AttemptAcquire(address))
        {
            first.IsAcquired.Should().BeTrue();
        }

        using (var second = limiter.AttemptAcquire(address))
        {
            second.IsAcquired.Should().BeFalse();
        }

        var deadline = DateTime.UtcNow.AddSeconds(10);
        var admittedAgain = false;
        while (!admittedAgain && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
            using var lease = limiter.AttemptAcquire(address);
            admittedAgain = lease.IsAcquired;
        }

        admittedAgain.Should().BeTrue("both windows open again once they end");
    }
}
