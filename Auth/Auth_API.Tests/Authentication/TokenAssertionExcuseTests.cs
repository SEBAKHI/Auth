using System.Collections;
using System.Reflection;
using System.Text;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.ClassifyTokenClient;
using Auth.Domain.Errors;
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
/// OI-326 B2, T-C6: D4 (b), the owner's decision on row 472. A verified, first-seen assertion
/// records its key with the /64 it came from for an access token's life; a later request from that
/// /64 claiming that key skips the /48's gate, takes no place there, stays on the /64's gate, and
/// its failures count on the /64 alone. No allowance per application across networks.
/// </summary>
/// <remarks>
/// The budget's own rules first, on a stepping clock; then the record and the holder of a copy,
/// through the real <see cref="TokenClientClassificationMiddleware"/> with the verification
/// stubbed. With the real authenticator and real ES256 assertions, the holder of a captured,
/// unspent assertion on another network is TB3 in <see cref="TokenBudgetPerApplicationTests"/>.
/// </remarks>
public sealed class TokenAssertionExcuseTests
{
    private const int PerNetwork = 3;

    /// <summary>The server's /64, in the /48 its neighbours fill.</summary>
    private const string Server = "2001:db8:70:aaaa::10";

    private static readonly Guid Application = Guid.NewGuid();

    private static TokenAssertionFailureBudget Budget(TimeProvider? clock = null) =>
        new(() => 0, () => new FixedWindowBudget(PerNetwork, 3600), () => TimeSpan.FromMinutes(15), clock);

    private static RateLimitAddress Network(string address) => RateLimitAddress.Parse(address);

    /// <summary>
    /// Fifty neighbouring /64s of the server's /48 fail their whole allowance, leaving the /48
    /// <paramref name="room"/> failures short of full.
    /// </summary>
    private static void NeighboursFail(TokenAssertionFailureBudget budget, int room = 0)
    {
        var failures = RateLimitWideLayer.PermitsFor(PerNetwork) - room;
        for (var i = 0; i < failures; i++)
        {
            using var reservation = budget.TryReserve(Network($"2001:db8:70:{i / PerNetwork:x}::1"))!;
            reservation.Failed();
        }
    }

    #region The budget

    [Fact]
    public void AnExcusedRequest_PassesTheFullSlash48_AndStaysOnItsSlash64sGate()
    {
        var budget = Budget();
        budget.Verified(Network(Server), "kid-1");
        NeighboursFail(budget);

        budget.TryReserve(Network("2001:db8:70:bbbb::1")).Should().BeNull("the /48 is full");
        using (var excused = budget.TryReserve(Network(Server), "kid-1"))
        {
            excused.Should().NotBeNull("the key verified from this /64: the /48's gate does not hold it");
        }

        for (var i = 0; i < PerNetwork; i++)
        {
            using var reservation = budget.TryReserve(Network(Server), "kid-1")!;
            reservation.Failed();
        }

        budget.TryReserve(Network(Server), "kid-1").Should().BeNull("its own /64 has failed its allowance: that gate stays");
    }

    [Fact]
    public void AnExcusedFailure_CountsOnTheSlash64Alone_NotOnTheSlash48()
    {
        var budget = Budget();
        budget.Verified(Network(Server), "kid-1");
        NeighboursFail(budget, room: 1);

        using (var excused = budget.TryReserve(Network(Server), "kid-1")!)
        {
            excused.Failed();
        }

        using (var last = budget.TryReserve(Network("2001:db8:70:bbbb::1")))
        {
            last.Should().NotBeNull("the /48 still has its last place: the excused failure did not count there");
            last!.Failed();
        }

        budget.TryReserve(Network("2001:db8:70:cccc::1")).Should().BeNull("now the /48 is full");
    }

    [Fact]
    public void AnotherApplicationsKey_FromTheSameSlash64_IsNotExcused()
    {
        var budget = Budget();
        budget.Verified(Network(Server), "kid-1");
        NeighboursFail(budget);

        budget.TryReserve(Network(Server), "kid-2").Should().BeNull("another key from the same /64 is held by the /48");
        budget.TryReserve(Network(Server)).Should().BeNull("and so is a request that claims no key");
        budget.TryReserve(Network("2001:db8:70:aaab::10"), "kid-1").Should().BeNull("and the key from another /64 of the /48");
    }

    [Fact]
    public void TheExcuse_EndsWithTheTokenLifetime_AndIsForgotten()
    {
        var clock = new SteppingClock();
        var budget = Budget(clock);
        budget.Verified(Network(Server), "kid-1");
        NeighboursFail(budget);

        clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
        using (var excused = budget.TryReserve(Network(Server), "kid-1"))
        {
            excused.Should().NotBeNull("within the token lifetime");
        }

        clock.Advance(TimeSpan.FromSeconds(2));
        budget.TryReserve(Network(Server), "kid-1").Should().BeNull("the excuse ended with the token lifetime");

        budget.Verified(Network("2001:db8:71::1"), "kid-3");
        Excuses(budget).Should().Be(1, "the next record forgets the ended one: the memory stays bounded");
    }

    [Theory]
    [InlineData(15, 15)]
    [InlineData(1440, 1440)]
    [InlineData(1, 5)]
    [InlineData(0, 5)]
    public void TheExcuse_LastsAsLongAsTheLongestTokenAnAssertionObtains(int accessTokenMinutes, int excuseMinutes)
    {
        // A machine token and an exchanged token live five minutes: a server renewing only those
        // keeps its excuse even when the access-token lifetime is set shorter.
        TokenAssertionFailureBudget.ExcuseLifetime(new JwtSettings { AccessTokenLifetimeMinutes = accessTokenMinutes })
            .Should().Be(TimeSpan.FromMinutes(excuseMinutes));
    }

    #endregion

    #region Through the classification

    [Fact]
    public async Task TheFirstVerifiedAssertion_RecordsTheExcuse()
    {
        var budget = Budget();
        var classification = Classification(budget);

        (await ClassifyAsync(classification, Verifying("jti-1"), "kid-1", Server))
            .Should().NotBe(TokenRequestClass.Refused).And.NotBe(TokenRequestClass.ByAddress, "a verified, first-seen assertion reaches its application");
        NeighboursFail(budget);

        (await ClassifyAsync(classification, Verifying("jti-2"), "kid-1", Server))
            .Should().NotBe(TokenRequestClass.Refused, "its key, verified from this /64, excuses it from the full /48");
        (await ClassifyAsync(classification, Verifying("jti-3"), "kid-1", "2001:db8:70:aaab::10"))
            .Should().Be(TokenRequestClass.Refused, "another /64 of the /48 has no excuse");
    }

    [Fact]
    public async Task AForgedAssertion_OrACopy_ThatClaimsTheKey_RecordsNothing()
    {
        var budget = Budget();
        var classification = Classification(budget);

        // An assertion that claims the key and does not verify; then a copy of one first seen
        // from another network, which verifies but reaches no application.
        (await ClassifyAsync(classification, Failing(), "kid-1", Server)).Should().Be(TokenRequestClass.ByAddress);
        (await ClassifyAsync(classification, Verifying("jti-1"), "kid-1", "198.51.100.71")).Should().NotBe(TokenRequestClass.ByAddress);
        (await ClassifyAsync(classification, Verifying("jti-1"), "kid-1", Server)).Should().Be(TokenRequestClass.ByAddress, "a copy");

        // The server's two failures count on the /48 as well: the neighbours fill the rest.
        NeighboursFail(budget, room: 2);

        (await ClassifyAsync(classification, Verifying("jti-2"), "kid-1", Server))
            .Should().Be(TokenRequestClass.Refused, "neither a claim nor a copy recorded an excuse: the full /48 holds the request");
    }

    [Fact]
    public async Task ACapturedAssertionsHolder_OnOtherNetworks_DoesNotRefuseTheServersRenewals()
    {
        var budget = Budget();
        var classification = Classification(budget);
        (await ClassifyAsync(classification, Verifying("jti-1"), "kid-1", Server)).Should().NotBe(TokenRequestClass.ByAddress);

        // The holder of a copy replays it from three networks, past each one's allowance.
        foreach (var holder in new[] { "198.51.100.71", "198.51.100.72", "2001:db8:90::1" })
        {
            for (var i = 0; i <= PerNetwork; i++)
            {
                (await ClassifyAsync(classification, Verifying("jti-1"), "kid-1", holder))
                    .Should().BeOneOf(new object[] { TokenRequestClass.ByAddress, TokenRequestClass.Refused }, "a copy never reaches the application");
            }
        }

        for (var i = 2; i < 2 + 3 * PerNetwork; i++)
        {
            (await ClassifyAsync(classification, Verifying($"jti-{i}"), "kid-1", Server))
                .Should().NotBe(TokenRequestClass.Refused, "the copies failed on the holder's networks alone: no allowance per application to fill");
        }
    }

    #endregion

    #region Helpers

    private static TokenClientClassificationMiddleware Classification(TokenAssertionFailureBudget budget) =>
        new(_ => Task.CompletedTask, budget, new TokenAssertionSightings(TimeProvider.System));

    /// <summary>A verification that verifies every assertion as <see cref="Application"/>'s, with <paramref name="jti"/>.</summary>
    private static ISender Verifying(string jti)
    {
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<ClassifyTokenClientQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<VerifiedTokenClient>)new VerifiedTokenClient(Application, jti, DateTime.UtcNow.AddMinutes(5)));
        return sender.Object;
    }

    /// <summary>A verification that never succeeds.</summary>
    private static ISender Failing()
    {
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<ClassifyTokenClientQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<VerifiedTokenClient>)AuthErrors.InvalidClient);
        return sender.Object;
    }

    /// <summary>A token request from <paramref name="address"/> whose assertion claims <paramref name="keyId"/>.</summary>
    private static async Task<TokenRequestClass> ClassifyAsync(
        TokenClientClassificationMiddleware classification, ISender sender, string keyId, string address)
    {
        var bytes = Encoding.UTF8.GetBytes(
            "grant_type=refresh_token&refresh_token=r"
            + "&client_assertion_type=urn%3Aietf%3Aparams%3Aoauth%3Aclient-assertion-type%3Ajwt-bearer&client_assertion=x");
        var context = new DefaultHttpContext { RequestServices = ClaimingAuthenticator.Services(keyId) };
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new ClassifiesTokenClientAttribute()), "token"));
        context.Request.Method = HttpMethods.Post;
        context.Request.ContentType = "application/x-www-form-urlencoded";
        context.Request.ContentLength = bytes.Length;
        context.Request.Body = new MemoryStream(bytes);
        context.Request.ForwardedFor(address);

        await classification.InvokeAsync(context, sender);
        return TokenRequestClass.Of(context);
    }

    /// <summary>How many excuses the budget remembers.</summary>
    private static int Excuses(TokenAssertionFailureBudget budget) =>
        ((ICollection)typeof(TokenAssertionFailureBudget).GetField("_excusedUntil", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(budget)!).Count;

    #endregion
}
