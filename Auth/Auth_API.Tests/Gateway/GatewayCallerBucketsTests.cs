using System.Globalization;
using System.Threading.RateLimiting;
using API_Gateway.Configuration;
using API_Gateway.RateLimiting;
using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// OI-326 PR C at the gateway's buckets. T-G3: the global bucket, auth, api and admin count a verified
/// person on their own partition; with the API's keys, auth and api leave a request without a person
/// to the global bucket (Q4), authorize and its resume included since PR E (T-E8); without them every
/// bucket counts the network, as before. T-G4: many people behind one network each have the network's numbers, with no network cap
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
        using var wide = new RateLimitWideLayer();
        foreach (var path in new[] { "/api/v1/Auth/login", "/api/v1/Auth/authorize", "/api/v1/Auth/authorize/resume" })
        {
            Bucket("auth", Context(path, caller), wide, permits: 3).PartitionKey
                .Should().Be(RateLimitSubject.Address(Office).Key(Prefix), "without the keys auth counts {0} on the network", path);
        }
    }

    [Fact]
    public void AVerifiedPerson_CountsOnTheirOwnPartition_AndIsNeverLeftToTheGlobalBucket()
    {
        var caller = new GatewayCaller(HoldsKeys: true, Person: "alice");

        caller.Subject(Office).Key(Prefix).Should().Be("v7:sub:alice");
        caller.LeftToTheGlobalBucket.Should().BeFalse();
    }

    /// <summary>
    /// T-E8 (OI-326 PR E): with the API's keys, auth leaves every request without a person to the global
    /// bucket, authorize and authorize/resume as well, since the API counts what they write (R1, and the code
    /// budget). A burst far above auth's permits passes auth, and the global bucket still counts the network.
    /// Deliberate break: keep the exception for the two endpoints; their rows are refused after three.
    /// </summary>
    [Theory]
    [InlineData("/api/v1/Auth/login")]
    [InlineData("/api/v1/auth/2fa/verify")]
    [InlineData("/api/v1/Auth/authorize")]
    [InlineData("/api/v2/AUTH/AUTHORIZE/")]
    [InlineData("/api/v1/Auth/authorize/resume")]
    public void WithTheApisKeys_ARequestWithoutAPerson_IsLeftToTheGlobalBucket_AuthorizeIncluded(string path)
    {
        var caller = new GatewayCaller(HoldsKeys: true, Person: null);
        var context = Context(path, caller);
        using var wide = new RateLimitWideLayer();
        using var auth = PartitionedRateLimiter.Create<HttpContext, string>(request => Bucket("auth", request, wide, permits: 3));

        caller.LeftToTheGlobalBucket.Should().BeTrue("api and auth leave it to the global bucket (Q4)");
        for (var request = 0; request < 10; request++)
        {
            auth.AttemptAcquire(context).IsAcquired.Should().BeTrue("auth leaves {0} to the global bucket, authorize and its resume since PR E", path);
        }

        Bucket("global", context, wide, permits: 3).PartitionKey
            .Should().Be(RateLimitSubject.Address(Office).Key(Prefix), "the global bucket still counts the network");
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

    #region OI-288: the person a refusal's line names

    /// <summary>
    /// A refusal names the person exactly where the bucket that refused counted them: for every bucket built here, on an
    /// endpoint of the rate-limit identity and on another, the name goes with the partition's own key.
    /// </summary>
    [Theory]
    [InlineData("global")]
    [InlineData("auth")]
    [InlineData("api")]
    [InlineData("admin")]
    [InlineData("token")]
    public void ThePersonNamed_IsTheOneTheBucketCounted(string scope)
    {
        using var wide = new RateLimitWideLayer();
        foreach (var caller in new[] { default, new GatewayCaller(HoldsKeys: true, Person: null), new GatewayCaller(HoldsKeys: true, Person: "alice") })
        {
            foreach (var (method, path) in new[] { ("GET", "/api/v1/Auth/end-session"), ("POST", "/api/v1/Auth/token"), ("GET", "/api/v1/users") })
            {
                var context = Context(path, caller);
                context.Request.Method = method;

                var counted = Bucket(scope, context, wide, permits: 3).PartitionKey == "v7:sub:alice";

                GatewayPartitions.PersonCountedIn(scope, context)
                    .Should().Be(counted ? "alice" : null, "{0} {1} in {2}", method, path, scope);
            }
        }
    }

    /// <summary>The policies Program.cs builds by itself count the network, whoever is signed in.</summary>
    [Theory]
    [InlineData("register")]
    [InlineData("registration-followup")]
    [InlineData("passkey-lookup")]
    [InlineData("app-read")]
    public void ABucketThatCountsTheNetwork_NamesNobody(string scope) =>
        GatewayPartitions.PersonCountedIn(scope, Context("/api/v1/Auth/register", new GatewayCaller(HoldsKeys: true, Person: "alice")))
            .Should().BeNull();

    #endregion

    #region OI-288: one client, one count, in any language

    /// <summary>
    /// The counting key of a gateway that has not read the API's settings yet is one string in every language the
    /// product answers in: a client that changes its language counts in the same bucket.
    /// Deliberate break: give the settings' first version a minus sign; red.
    /// </summary>
    [Fact]
    public void BeforeTheFirstPull_AClientsKey_IsTheSameInEveryLanguage()
    {
        var settings = new GatewayRuntimeSettingsProvider(new ConfigurationBuilder().Build()).Current;
        using var wide = new RateLimitWideLayer();
        var before = CultureInfo.CurrentCulture;
        try
        {
            var keys = new[] { "en", "ar", "tr", "fr", "zh", "ur", "fa" }.Select(language =>
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(language);
                return GatewayPartitions.Global(
                    Context("/api/v1/Auth/login", default), settings.RateLimits, settings.Version, Office, wide).PartitionKey;
            }).ToList();

            keys.Should().HaveCount(7);
            keys.Distinct().Should().ContainSingle();
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    #endregion

    /// <summary>
    /// A bucket as the gateway builds it (<see cref="GatewayBuckets"/>, the builders its Program.cs calls; review of #231,
    /// R2-7), at <paramref name="permits"/> a minute.
    /// </summary>
    private static RateLimitPartition<string> Bucket(string scope, HttpContext context, RateLimitWideLayer wide, int permits) =>
        GatewayBuckets.Of(scope, context, Office, wide, permits);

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

}
