using System.Text;
using Auth.Application.Features.Authentication.ClassifyTokenClient;
using Auth.Domain.Errors;
using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using Auth_API.Common.Middleware;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// OI-326 PR A, review round (F1): the token endpoint's allowance of assertions that do not verify
/// counts on the client's network, an IPv6 /64 with its /48, never on the address as written. Each
/// request goes through the real <see cref="TokenClientClassificationMiddleware"/>, from the address
/// the gateway states; the verification is a stub that fails, throws or waits.
/// </summary>
public sealed class TokenAssertionFailureNetworkTests
{
    private const string Form =
        "grant_type=refresh_token&refresh_token=r" +
        "&client_assertion_type=urn%3Aietf%3Aparams%3Aoauth%3Aclient-assertion-type%3Ajwt-bearer&client_assertion=x";

    private static DefaultHttpContext TokenRequest(string address)
    {
        var bytes = Encoding.UTF8.GetBytes(Form);
        var context = new DefaultHttpContext { RequestServices = ClaimingAuthenticator.Services() };
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new ClassifiesTokenClientAttribute()), "token"));
        context.Request.Method = HttpMethods.Post;
        context.Request.ContentType = "application/x-www-form-urlencoded";
        context.Request.ContentLength = bytes.Length;
        context.Request.Body = new MemoryStream(bytes);
        context.Request.ForwardedFor(address);
        return context;
    }

    private static TokenClientClassificationMiddleware Classification(TokenAssertionFailureBudget failures) =>
        new(_ => Task.CompletedTask, failures, new TokenAssertionSightings(TimeProvider.System));

    private static TokenAssertionFailureBudget Allowance(int perNetwork) =>
        new(() => 0, () => new FixedWindowBudget(perNetwork, 3600));

    /// <summary>A verification that never succeeds: every request it sees is charged.</summary>
    private static Mock<ISender> Failing()
    {
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<ClassifyTokenClientQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<VerifiedTokenClient>)AuthErrors.InvalidClient);
        return sender;
    }

    /// <summary>Whether the request was verified, rather than refused before any verification.</summary>
    private static async Task<bool> VerifiedAsync(TokenClientClassificationMiddleware classification, ISender sender, string address)
    {
        var context = TokenRequest(address);
        await classification.InvokeAsync(context, sender);
        return TokenRequestClass.Of(context) != TokenRequestClass.Refused;
    }

    [Fact]
    public async Task TwoAddressesOfOneSlash64_ShareTheAllowance()
    {
        using var failures = Allowance(perNetwork: 3);
        var classification = Classification(failures);
        var sender = Failing();

        (await VerifiedAsync(classification, sender.Object, "2001:db8:1:2::1")).Should().BeTrue();
        (await VerifiedAsync(classification, sender.Object, "2001:db8:1:2::2")).Should().BeTrue();
        (await VerifiedAsync(classification, sender.Object, "2001:db8:1:2:ffff::3")).Should().BeTrue();

        (await VerifiedAsync(classification, sender.Object, "2001:db8:1:2::4")).Should().BeFalse(
            "a new address of the same /64 is the same allowance, already spent");
        (await VerifiedAsync(classification, sender.Object, "2001:db8:1:3::1")).Should().BeTrue("another /64 has its own");
    }

    [Fact]
    public async Task AnIPv4Client_KeepsItsOwnAllowance_AndNoSecondLayer()
    {
        using var failures = Allowance(perNetwork: 2);
        var classification = Classification(failures);
        var sender = Failing();

        (await VerifiedAsync(classification, sender.Object, "203.0.113.7")).Should().BeTrue();
        (await VerifiedAsync(classification, sender.Object, "::ffff:203.0.113.7")).Should().BeTrue();
        (await VerifiedAsync(classification, sender.Object, "203.0.113.7")).Should().BeFalse("the same client, in either form");

        var others = 0;
        for (var n = 1; n <= 60; n++)
        {
            for (var i = 0; i < 2; i++)
            {
                others += await VerifiedAsync(classification, sender.Object, $"198.51.100.{n}") ? 1 : 0;
            }
        }

        others.Should().Be(120, "IPv4 addresses share no second layer");
    }

    [Fact]
    public async Task TheSlash48_RefusesOnceFiftyAllowancesHaveFailedAcrossItsSlash64s()
    {
        const int perNetwork = 2;
        using var failures = Allowance(perNetwork);
        var classification = Classification(failures);
        var sender = Failing();

        var verified = 0;
        for (var n = 0; n < RateLimitWideLayer.Factor; n++)
        {
            for (var i = 0; i < perNetwork; i++)
            {
                verified += await VerifiedAsync(classification, sender.Object, $"2001:db8:4:{n:x}::1") ? 1 : 0;
            }
        }

        verified.Should().Be(perNetwork * RateLimitWideLayer.Factor);
        (await VerifiedAsync(classification, sender.Object, $"2001:db8:4:{RateLimitWideLayer.Factor:x}::1")).Should().BeFalse(
            "the fifty-first /64 has its own allowance, but its /48 has failed fifty allowances");
        (await VerifiedAsync(classification, sender.Object, "2001:db8:5:1::1")).Should().BeTrue("another /48 has its own");
    }

    /// <summary>
    /// The /64's own window decides whether the /64 has failed. A neighbour's failure must not
    /// hold back the verifications of a /64 that has not failed: it has no failure to bound.
    /// </summary>
    [Fact]
    public async Task ANeighboursFailures_DoNotHoldBackASlash64ThatHasNotFailed()
    {
        const int perNetwork = 2;
        using var failures = Allowance(perNetwork);
        var classification = Classification(failures);

        (await VerifiedAsync(classification, Failing().Object, "2001:db8:6:1::1")).Should().BeTrue("the neighbour fails once");

        // Three verifications at once from a /64 that never failed: more than its own allowance.
        var release = new TaskCompletionSource<ErrorOr<VerifiedTokenClient>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        var waiting = new Mock<ISender>();
        waiting.Setup(s => s.Send(It.IsAny<ClassifyTokenClientQuery>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                Interlocked.Increment(ref started);
                return release.Task;
            });

        var contexts = Enumerable.Range(1, perNetwork + 1).Select(n => TokenRequest($"2001:db8:6:2::{n}")).ToList();
        var running = contexts.Select(context => classification.InvokeAsync(context, waiting.Object)).ToList();

        Volatile.Read(ref started).Should().Be(perNetwork + 1, "none is held back by the neighbour's failure");

        release.SetResult(AuthErrors.InvalidClient);
        await Task.WhenAll(running);
        contexts.Should().OnlyContain(context => TokenRequestClass.Of(context) != TokenRequestClass.Refused);
    }

    [Fact]
    public async Task AThrowDuringVerification_GivesTheSlash64sPlaceBack()
    {
        using var failures = Allowance(perNetwork: 3);
        var classification = Classification(failures);
        const string address = "2001:db8:7:1::1";

        (await VerifiedAsync(classification, Failing().Object, address)).Should().BeTrue("the /64 fails once: its places are held from now on");

        var throwing = new Mock<ISender>();
        throwing.Setup(s => s.Send(It.IsAny<ClassifyTokenClientQuery>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the key table could not be read"));
        var thrown = () => classification.InvokeAsync(TokenRequest(address), throwing.Object);
        await thrown.Should().ThrowAsync<InvalidOperationException>();

        // Two failures counted, one left: the place the throw held must be back for it.
        (await VerifiedAsync(classification, Failing().Object, address)).Should().BeTrue();
        (await VerifiedAsync(classification, Failing().Object, address)).Should().BeFalse("now the allowance is spent");
    }

    [Fact]
    public async Task AThrowDuringVerification_GivesTheSlash48sPlaceBack()
    {
        const int perNetwork = 2;
        using var failures = Allowance(perNetwork);
        var classification = Classification(failures);
        var sender = Failing();

        // Forty-nine /64s spend their allowances: the /48 has two failures left, and holds places.
        for (var n = 0; n < RateLimitWideLayer.Factor - 1; n++)
        {
            for (var i = 0; i < perNetwork; i++)
            {
                (await VerifiedAsync(classification, sender.Object, $"2001:db8:8:{n:x}::1")).Should().BeTrue();
            }
        }

        var throwing = new Mock<ISender>();
        throwing.Setup(s => s.Send(It.IsAny<ClassifyTokenClientQuery>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException("the client went away during the key read"));
        var thrown = () => classification.InvokeAsync(TokenRequest("2001:db8:8:ff::1"), throwing.Object);
        await thrown.Should().ThrowAsync<OperationCanceledException>();

        // One failure left in the /48: the place the throw held there must be back for it.
        (await VerifiedAsync(classification, sender.Object, "2001:db8:8:fe::1")).Should().BeTrue();
        (await VerifiedAsync(classification, sender.Object, "2001:db8:8:fd::1")).Should().BeFalse("now the /48 is spent");
    }

    #region One reading of the allowance per reservation (OI-326 B2, T-C7: the review's F3 of #225, on this budget)

    [Fact]
    public void RaisingTheNumber_WithoutAVersionBump_NeverHoldsBackANetworkThatHasNotFailed()
    {
        var limit = 20;
        using var budget = new TokenAssertionFailureBudget(() => 3, () => new FixedWindowBudget(limit, 3600));
        budget.TryReserve(RateLimitAddress.Parse("203.0.113.7"))!.Dispose();

        // A reloaded file, or the database settings switched off: the number changes, the version does not.
        limit = 40;

        // Nothing it sent has failed: however many verifications run at once, none is held back.
        var running = Enumerable.Range(0, 30).Select(_ => budget.TryReserve(RateLimitAddress.Parse("203.0.113.7"))).ToList();
        try
        {
            running.Should().OnlyContain(reservation => reservation != null, "the network has no failure in its window");
        }
        finally
        {
            running.ForEach(reservation => reservation?.Dispose());
        }
    }

    [Fact]
    public void LoweringTheNumber_WithoutAVersionBump_RefusesAtTheNewNumber()
    {
        var limit = 20;
        using var budget = new TokenAssertionFailureBudget(() => 3, () => new FixedWindowBudget(limit, 3600));
        using (var first = budget.TryReserve(RateLimitAddress.Parse("203.0.113.8"))!)
        {
            first.Failed();
        }

        limit = 10;
        var admitted = 0;
        while (admitted < 100 && budget.TryReserve(RateLimitAddress.Parse("203.0.113.8")) is { } next)
        {
            next.Failed();
            next.Dispose();
            admitted++;
        }

        admitted.Should().Be(10, "the new number sizes the window it is compared with: ten failures fill an allowance of ten");
    }

    #endregion
}
