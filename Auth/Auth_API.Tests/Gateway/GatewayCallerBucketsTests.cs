using System.Threading.RateLimiting;
using API_Gateway.RateLimiting;
using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using Microsoft.AspNetCore.Http;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// OI-326 PR C at the gateway's buckets. T-G3: the global bucket, auth, api and admin count a verified
/// person on their own partition; with the API's keys, auth (but authorize) and api leave a request
/// without a person to the global bucket (Q4); without them every bucket counts the network, as
/// before. T-G4: many people behind one network each have the network's numbers, with no network cap
/// above them (Q1). T-G7: the partition keys. The partitioners here are built as Program.cs builds them,
/// which <c>RateLimitSubjectGuardTests.EveryGatewayBucket_CountsItsSubject_UnderItsOwnScope</c> pins.
/// </summary>
public sealed class GatewayCallerBucketsTests
{
    private const string Prefix = "v7:";
    private static readonly RateLimitAddress Office = RateLimitAddress.Parse("2001:db8:5:1::10");

    #region T-G3: each bucket's rule

    [Fact]
    public void WithoutTheApisKeys_EveryBucketCountsTheNetwork_AsBefore()
    {
        var caller = default(GatewayCaller);

        caller.Subject(Office).Key(Prefix).Should().Be(RateLimitSubject.Address(Office).Key(Prefix));
        caller.LeftToTheGlobalBucket.Should().BeFalse("Q4 applies only while the gateway holds the keys that verify a person");
        caller.LeavesAuthToTheGlobalBucket(Request("/api/v1/Auth/login")).Should().BeFalse();
        caller.LeavesAuthToTheGlobalBucket(Request("/api/v1/Auth/authorize")).Should().BeFalse();
    }

    [Fact]
    public void AVerifiedPerson_CountsOnTheirOwnPartition_AndIsNeverLeftToTheGlobalBucket()
    {
        var caller = new GatewayCaller(HoldsKeys: true, Person: "alice");

        caller.Subject(Office).Key(Prefix).Should().Be("v7:sub:alice");
        caller.LeftToTheGlobalBucket.Should().BeFalse();
        caller.LeavesAuthToTheGlobalBucket(Request("/api/v1/Auth/logout")).Should().BeFalse();
    }

    [Theory]
    [InlineData("/api/v1/Auth/login", true)]
    [InlineData("/api/v1/auth/2fa/verify", true)]
    [InlineData("/api/v1/Auth/authorize-something", true)]
    [InlineData("/api/v1/Auth/authorize", false)]
    [InlineData("/api/v2/AUTH/AUTHORIZE/", false)]
    [InlineData("/api/v1/Auth/authorize/resume", false)]
    [InlineData("/api/v1/Auth/authorize/resume/more", true)]
    public void WithTheApisKeys_ARequestWithoutAPerson_IsLeftToTheGlobalBucket_ButAuthorizeStaysOnTheNetwork(string path, bool leftToGlobal)
    {
        var caller = new GatewayCaller(HoldsKeys: true, Person: null);

        caller.LeftToTheGlobalBucket.Should().BeTrue("api leaves it to the global bucket (Q4)");
        caller.LeavesAuthToTheGlobalBucket(Request(path)).Should().Be(leftToGlobal,
            "auth leaves it to the global bucket, except authorize and authorize/resume until PR E (row 473)");
        caller.Subject(Office).Key(Prefix).Should().Be(RateLimitSubject.Address(Office).Key(Prefix), "whatever counts it, counts the network");
    }

    [Theory]
    [InlineData("global")]
    [InlineData("api")]
    [InlineData("auth")]
    [InlineData("admin")]
    public void WithTheApisKeys_ARequestWithoutAPerson_CountsWhereItsBucketSays(string scope)
    {
        using var wide = new RateLimitWideLayer();
        var context = Context("/api/v1/Auth/login", new GatewayCaller(HoldsKeys: true, Person: null));

        var key = Bucket(scope, context, wide, permits: 3).PartitionKey;

        key.Should().Be(scope is "api" or "auth" ? scope : RateLimitSubject.Address(Office).Key(Prefix),
            "api and auth leave it to the global bucket (a partition with no limit); the global bucket and admin count the network");
    }

    #endregion

    #region T-G4: many people behind one network (Q1)

    [Theory]
    [InlineData("global")]
    [InlineData("api")]
    [InlineData("auth")]
    [InlineData("admin")]
    public async Task ManyPeopleBehindOneNetwork_EachHaveTheNetworksNumbers_WithNoNetworkCapAboveThem(string scope)
    {
        using var wide = new RateLimitWideLayer();
        using var limiter = PartitionedRateLimiter.Create<HttpContext, string>(context => Bucket(scope, context, wide, permits: 3));

        // Sixty people, three each: 180, above the 150 the network's /48 would allow (50 x 3).
        for (var person = 0; person < 60; person++)
        {
            var context = Context("/api/v1/Auth/me", new GatewayCaller(HoldsKeys: true, Person: $"person-{person}"));
            for (var request = 0; request < 3; request++)
            {
                (await limiter.AcquireAsync(context)).IsAcquired.Should().BeTrue("person {0} has the network's numbers in {1}", person, scope);
            }

            limiter.AttemptAcquire(context).IsAcquired.Should().BeFalse("and only those: {0} counts the person at the network's number", scope);
        }

        var network = Context("/api/v1/Auth/me", default);
        for (var request = 0; request < 3; request++)
        {
            limiter.AttemptAcquire(network).IsAcquired.Should().BeTrue("the network's own partition is whole");
        }
    }

    #endregion

    #region T-G7: the partition keys

    [Fact]
    public void APersonsKey_IsTheirSubject_UnderThePrefix_WithNoSlash48()
    {
        var person = new GatewayCaller(HoldsKeys: true, Person: "6f9619ff-8b86-d011-b42d-00c04fc964ff").Subject(Office);

        person.Key(Prefix).Should().Be("v7:sub:6f9619ff-8b86-d011-b42d-00c04fc964ff");
        person.Key(BrowserRequestBarrier.PartitionPrefix(Prefix, "cross-site-navigation"))
            .Should().Be("v7:cross-site-navigation:sub:6f9619ff-8b86-d011-b42d-00c04fc964ff", "the barrier's partition applies to a person too");
        person.WideKey(Prefix).Should().BeNull("a person's partition has no /48 layer");
    }

    [Fact]
    public void TheNetworksKeys_AreAsBefore_WithTheirSlash48()
    {
        var network = default(GatewayCaller).Subject(Office);
        var withKeys = new GatewayCaller(HoldsKeys: true, Person: null).Subject(Office);

        network.Key(Prefix).Should().Be(RateLimitSubject.Address(Office).Key(Prefix)).And.StartWith("v7:ip:");
        withKeys.Key(Prefix).Should().Be(network.Key(Prefix));
        network.WideKey(Prefix).Should().Be(RateLimitSubject.Address(Office).WideKey(Prefix)).And.NotBeNull("an IPv6 network keeps its /48");
    }

    #endregion

    /// <summary>A bucket as Program.cs builds it, at <paramref name="permits"/> a minute.</summary>
    private static RateLimitPartition<string> Bucket(string scope, HttpContext context, RateLimitWideLayer wide, int permits)
    {
        var caller = GatewayCaller.Of(context);
        if (scope == "auth" && caller.LeavesAuthToTheGlobalBucket(context.Request))
        {
            return RateLimitPartition.GetNoLimiter("auth");
        }

        if (scope == "api" && caller.LeftToTheGlobalBucket)
        {
            return RateLimitPartition.GetNoLimiter("api");
        }

        return caller.Subject(Office).FixedWindow(
            BrowserRequestBarrier.PartitionPrefix(Prefix, context),
            wide,
            scope,
            () => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    }

    private static HttpContext Context(string path, GatewayCaller caller)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        if (caller != default)
        {
            caller.MarkOn(context);
        }

        return context;
    }

    private static HttpRequest Request(string path) => new DefaultHttpContext { Request = { Method = "GET", Path = path } }.Request;
}
