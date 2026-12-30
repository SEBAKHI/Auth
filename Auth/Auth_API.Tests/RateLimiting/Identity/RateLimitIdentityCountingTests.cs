using System.Net;
using System.Text;
using System.Threading.RateLimiting;
using API_Gateway.RateLimiting;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.EndSession;
using Auth.Application.Features.Authentication.Login;
using Auth.Application.Features.Authentication.RefreshToken;
using Auth.Domain.Errors;
using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using Auth_API.Common;
using Auth_API.Common.Middleware;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Authentication.FirstParty;
using Auth_API.Tests.Authentication.OidcUserInfo;
using Auth_API.Tests.Gateway;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.RateLimiting.Identity;

/// <summary>
/// OI-326 PR D: what the identity counts, at both hosts. At the API, the REAL controller behind the limiter
/// and the token policy as Program.cs registers them, with small numbers; at the gateway, the real middleware
/// over what its poller applied, and each bucket as Program.cs builds it (pinned by RateLimitSubjectGuardTests).
/// T-D5: a valid identity on POST auth/login is never read. T-D6: each bucket's rule on the five endpoints.
/// T-D7: sign-outs spend nothing of the sign-in failure allowance. T-D8: the visitor's account bar. T-D9: a
/// navigation from another site to sign out counts on the person's partition apart. T-D10: sixty people
/// behind one /64.
/// </summary>
public sealed class RateLimitIdentityCountingTests : IAsyncLifetime, IDisposable
{
    private const string Refresh = "/api/v1/Auth/refresh";
    private const string EndSession = "/api/v1/Auth/end-session";
    private const string LogoutCookie = "/api/v1/Auth/logout/cookie";
    private const string Login = "/api/v1/Auth/login";
    private const string AccountBar = "/api/v1/Auth/account-bar";

    /// <summary>The office's address at the API (X-Forwarded-For).</summary>
    private const string Office = "203.0.113.40";

    private const int TokenPermits = 3;

    /// <summary>The gateway's partition prefix: the settings version, 7.</summary>
    private const string Prefix = "v7:";


    /// <summary>The office's network at the gateway.</summary>
    private static readonly RateLimitAddress OfficeNetwork = RateLimitAddress.Parse("2001:db8:5:1::10");

    private readonly UserInfoTokens _tokens = new();
    private readonly GatewayChannel _gateway = new();
    private readonly RateLimitWideLayer _wide = new();

    public Task InitializeAsync() => _gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys));

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        _wide.Dispose();
        _tokens.Dispose();
    }

    #region T-D5: read on the five alone

    [Fact]
    public async Task AValidIdentity_OnPostLogin_IsNeverRead_AtTheApi()
    {
        await using var host = await StartApiAsync();
        var person = Guid.NewGuid();
        string? onLogin = "unread", onRefresh = null;
        host.Sender.Setup(s => s.Send(It.IsAny<LoginCommand>(), It.IsAny<CancellationToken>()))
            .Callback(() => onLogin = RateLimitIdentityHolder.Of(CurrentRequest(host)))
            .ReturnsAsync((ErrorOr<LoginResponse>)UserErrors.InvalidCredentials);
        host.Sender.Setup(s => s.Send(It.IsAny<RefreshTokenCommand>(), It.IsAny<CancellationToken>()))
            .Callback(() => onRefresh = RateLimitIdentityHolder.Of(CurrentRequest(host)))
            .ReturnsAsync((ErrorOr<TokenResponse>)AuthErrors.InvalidClient);
        var identity = FirstPartyHost.Signer.GenerateRateLimitIdentity(person, FirstPartyHost.MintedIdpSessionEnds);

        await SendAsync(host, "POST", Login, identity, origin: FirstPartyHost.ConsoleApp, body: """{"email":"a@b.c","password":"x"}""");
        await SendAsync(host, "POST", Refresh, identity, body: """{"refreshToken":"a-refresh-token"}""");

        onLogin.Should().BeNull("POST auth/login is not one of the five: its request counts on the network whatever it carries");
        onRefresh.Should().Be(person.ToString(), "while the refresh, one of the five, reads it");
    }

    [Theory]
    [InlineData("POST", Login)]
    [InlineData("GET", "/api/v1/Auth/authorize")]
    [InlineData("GET", "/api/v1/Auth/authorize/resume")]
    [InlineData("GET", "/api/v1/Auth/organization-setup")]
    public async Task AValidIdentity_OnAnEndpointOutsideTheFive_NamesNoOne_AtTheGateway(string method, string path)
    {
        var context = await _gateway.MarkedAsync(method, path, identity: IdentityOf(Guid.NewGuid()));

        GatewayCaller.Of(context).Should().Be(new GatewayCaller(HoldsKeys: true, Person: null), "{0} {1} reads no identity", method, path);
        Bucket("global", context).PartitionKey.Should().Be(RateLimitSubject.Address(OfficeNetwork).Key(Prefix), "it counts on the network");
    }

    #endregion

    #region T-D6: each bucket's rule

    /// <summary>At the API, the token policy counts the person a verified identity names on its four session endpoints.</summary>
    [Theory]
    [InlineData("POST", Refresh)]
    [InlineData("GET", EndSession)]
    [InlineData("POST", EndSession)]
    [InlineData("POST", LogoutCookie)]
    public async Task AtTheApi_AVerifiedIdentity_CountsItsPerson_OnTheTokenPolicy(string method, string path)
    {
        await using var host = await StartApiAsync();
        var alice = ApiIdentity();
        var bob = ApiIdentity();

        for (var i = 0; i < TokenPermits; i++)
        {
            (await SendAsync(host, method, path, alice)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests, "{0} {1}", method, path);
        }

        (await SendAsync(host, method, path, alice)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "the person's own partition, at the token number");
        (await SendAsync(host, method, path, bob)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests, "another person behind the same network has their own");

        for (var i = 0; i < TokenPermits; i++)
        {
            (await SendAsync(host, method, path, identity: null)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests, "the network's own partition is whole");
        }

        (await SendAsync(host, method, path, identity: null)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "and counts at the same number");
        (await SendAsync(host, method, path, "not-an-identity")).StatusCode.Should().Be(HttpStatusCode.TooManyRequests,
            "an identity that does not verify names no one: its request counts on the network");
        host.Warnings.Should().Contain(line => line.Contains("limiter token,"), "the limiter's own refusal");
    }

    /// <summary>At the gateway, with the API's keys: global and each endpoint's own bucket count the identity's person.</summary>
    [Theory]
    [InlineData("GET", AccountBar, "api")]
    [InlineData("GET", EndSession, "token")]
    [InlineData("POST", Refresh, "token")]
    [InlineData("POST", LogoutCookie, "token")]
    [InlineData("POST", EndSession, "auth")]
    public async Task AtTheGateway_AVerifiedIdentity_CountsItsPerson_InTheGlobalBucketAndItsOwn(string method, string path, string bucket)
    {
        var alice = Guid.NewGuid();
        var context = await _gateway.MarkedAsync(method, path, identity: IdentityOf(alice));

        GatewayCaller.Of(context).Person.Should().Be(alice.ToString());
        Bucket("global", context).PartitionKey.Should().Be($"v7:sub:{alice}");
        Bucket(bucket, context).PartitionKey.Should().Be($"v7:sub:{alice}", "{0} {1} counts the person in {2}", method, path, bucket);
        RateLimitSubject.Person(alice.ToString()).WideKey(Prefix).Should().BeNull("a person's partition has no /48 layer");
    }

    /// <summary>
    /// Review of #231 (R2-8): on the five, a valid platform bearer names no one at the gateway, as at the API (I1).
    /// The request counts where one without a verified identity counts, the account bar as a visitor's.
    /// </summary>
    [Theory]
    [InlineData("GET", AccountBar, "api")]
    [InlineData("GET", EndSession, "token")]
    [InlineData("POST", Refresh, "token")]
    [InlineData("POST", LogoutCookie, "token")]
    [InlineData("POST", EndSession, "auth")]
    public async Task AtTheGateway_AValidPlatformBearer_OnEachOfTheFive_CountsNoPerson(string method, string path, string bucket)
    {
        var holder = TestHelpers.CreateUser();
        var bearer = _tokens.ForPlatform(holder);
        GatewayCaller.Of(await _gateway.MarkedAsync("GET", "/api/v1/Auth/me", token: bearer)).Person
            .Should().Be(holder.Id.ToString(), "the bearer is valid: elsewhere it names its person");

        var withBearer = await _gateway.MarkedAsync(method, path, token: bearer);
        var without = await _gateway.MarkedAsync(method, path);

        GatewayCaller.Of(withBearer).Person.Should().BeNull("{0} {1} reads no bearer", method, path);
        Bucket("global", withBearer).PartitionKey.Should().Be(Bucket("global", without).PartitionKey).And.NotContain("sub:");
        Bucket(bucket, withBearer).PartitionKey.Should().Be(Bucket(bucket, without).PartitionKey).And.NotContain("sub:");
    }

    /// <summary>
    /// Review of #231 (R2-9): the token bucket takes a person on the identity's endpoints only. On a token route with a
    /// method the API has no endpoint for (it answers 405), a valid bearer names its person at the gateway, which the
    /// global bucket counts, and the token bucket still counts the network.
    /// </summary>
    [Theory]
    [InlineData("PUT", "/api/v1/Auth/token")]
    [InlineData("GET", "/api/v1/Auth/revoke")]
    public async Task AtTheGateway_TheTokenBucket_TakesABearersPersonNowhere(string method, string path)
    {
        var holder = TestHelpers.CreateUser();
        var context = await _gateway.MarkedAsync(method, path, token: _tokens.ForPlatform(holder));

        GatewayCaller.Of(context).Person.Should().Be(holder.Id.ToString(), "a bearer names its person on a method the API has no endpoint for");
        Bucket("global", context).PartitionKey.Should().Be($"v7:sub:{holder.Id}");
        Bucket("token", context).PartitionKey.Should().Be(RateLimitSubject.Address(OfficeNetwork).Key(Prefix), "yet the token bucket counts the network");
    }

    /// <summary>Review of #231 (R2-8): a valid bearer and another person's identity, on the five, count the identity's person.</summary>
    [Theory]
    [InlineData("GET", AccountBar, "api")]
    [InlineData("GET", EndSession, "token")]
    [InlineData("POST", Refresh, "token")]
    [InlineData("POST", LogoutCookie, "token")]
    [InlineData("POST", EndSession, "auth")]
    public async Task AtTheGateway_AValidBearerAndAnotherPersonsIdentity_CountTheIdentitysPerson(string method, string path, string bucket)
    {
        var bob = Guid.NewGuid();
        var context = await _gateway.MarkedAsync(method, path, token: _tokens.ForPlatform(TestHelpers.CreateUser()), identity: IdentityOf(bob));

        GatewayCaller.Of(context).Person.Should().Be(bob.ToString());
        Bucket("global", context).PartitionKey.Should().Be($"v7:sub:{bob}");
        Bucket(bucket, context).PartitionKey.Should().Be($"v7:sub:{bob}", "{0} {1} counts the identity's person in {2}", method, path, bucket);
    }

    /// <summary>At the gateway, with the API's keys and no verified identity: as PR C left them.</summary>
    [Theory]
    [InlineData("GET", EndSession, "token")]
    [InlineData("POST", Refresh, "token")]
    [InlineData("POST", LogoutCookie, "token")]
    [InlineData("POST", EndSession, "auth")]
    public async Task AtTheGateway_WithoutAVerifiedIdentity_EachBucketCountsAsBefore(string method, string path, string bucket)
    {
        foreach (var identity in new[] { null, "not-an-identity" })
        {
            var context = await _gateway.MarkedAsync(method, path, identity: identity);

            Bucket("global", context).PartitionKey.Should().Be(RateLimitSubject.Address(OfficeNetwork).Key(Prefix));
            Bucket(bucket, context).PartitionKey.Should().Be(bucket == "auth" ? "auth" : RateLimitSubject.Address(OfficeNetwork).Key(Prefix),
                "the token bucket counts the network; auth leaves a request without a person to the global bucket (Q4)");
        }
    }

    /// <summary>Without the API's keys nothing changes at the gateway: no identity is verified, and every bucket counts the network.</summary>
    [Theory]
    [InlineData("GET", AccountBar, "api")]
    [InlineData("GET", EndSession, "token")]
    [InlineData("POST", Refresh, "token")]
    [InlineData("POST", LogoutCookie, "token")]
    [InlineData("POST", EndSession, "auth")]
    public async Task WithoutTheApisKeys_NothingChangesAtTheGateway(string method, string path, string bucket)
    {
        var withoutKeys = new GatewayChannel();
        var context = await withoutKeys.MarkedAsync(method, path, identity: IdentityOf(Guid.NewGuid()));

        GatewayCaller.Of(context).Should().Be(default(GatewayCaller));
        BrowserRequestBarrier.CountedApart(context).Should().BeNull("no visitor partition either");
        Bucket("global", context).PartitionKey.Should().Be(RateLimitSubject.Address(OfficeNetwork).Key(Prefix));
        Bucket(bucket, context).PartitionKey.Should().Be(RateLimitSubject.Address(OfficeNetwork).Key(Prefix));
    }

    #endregion

    #region T-D7: sign-outs spend no sign-in failure

    [Fact]
    public async Task FiftySignOutsFromOneNetwork_SpendNothingOfItsSignInFailureAllowance()
    {
        await using var host = await StartApiAsync(tokenPermits: 100, signInAllowance: true);
        host.Sender.Setup(s => s.Send(It.IsAny<LoginCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<LoginResponse>)UserErrors.InvalidCredentials);

        for (var i = 0; i < 50; i++)
        {
            (await SendAsync(host, "POST", EndSession, identity: null)).StatusCode.Should().Be(HttpStatusCode.NoContent, "sign-out {0} is answered", i + 1);
        }

        for (var i = 0; i < 20; i++)
        {
            (await SendAsync(host, "POST", Login, identity: null, origin: FirstPartyHost.ConsoleApp, body: """{"email":"a@b.c","password":"wrong"}"""))
                .StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests, "failure {0} of twenty: the sign-outs spent none", i + 1);
        }

        (await SendAsync(host, "POST", Login, identity: null, origin: FirstPartyHost.ConsoleApp, body: """{"email":"a@b.c","password":"wrong"}"""))
            .StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "the twenty-first failure is refused, as today");
        host.Warnings.Should().Contain(line => line.Contains("limiter login,"));
    }

    #endregion

    #region T-D8: the visitor's account bar

    [Fact]
    public async Task AVisitorsAccountBar_CountsInItsOwnPartition_AndFillingItRefusesNoSignIn()
    {
        using var global = PartitionedRateLimiter.Create<HttpContext, string>(context => Bucket("global", context, permits: 3));
        var visitor = await _gateway.MarkedAsync("GET", AccountBar);

        BrowserRequestBarrier.CountedApart(visitor).Should().Be(BrowserRequestBarrier.VisitorAccountBar);
        Bucket("global", visitor).PartitionKey.Should().Be($"v7:visitor-account-bar:{RateLimitSubject.Address(OfficeNetwork).Key("")}");
        Bucket("api", visitor).PartitionKey.Should().Be("api", "api leaves it to the global bucket (Q4)");

        for (var i = 0; i < 3; i++)
        {
            (await global.AcquireAsync(await _gateway.MarkedAsync("GET", AccountBar))).IsAcquired.Should().BeTrue();
        }

        global.AttemptAcquire(await _gateway.MarkedAsync("GET", AccountBar)).IsAcquired.Should().BeFalse("the visitors' partition is full: the bar hides");
        global.AttemptAcquire(await _gateway.MarkedAsync("POST", Login)).IsAcquired.Should().BeTrue("and no one's sign-in from that network is refused");
        var signedIn = Guid.NewGuid();
        var personsBar = await _gateway.MarkedAsync("GET", AccountBar, identity: IdentityOf(signedIn));
        Bucket("global", personsBar).PartitionKey.Should().Be($"v7:sub:{signedIn}", "a signed-in person's bar counts on their own partition");
        global.AttemptAcquire(personsBar).IsAcquired.Should().BeTrue("which the full visitors' partition does not touch");
    }

    /// <summary>Review of #231 (R2-7): the visitors' partition holds the network's numbers, no fewer (row 483: "at the same numbers").</summary>
    [Fact]
    public async Task AVisitorsPartition_HoldsTheNetworksNumbers()
    {
        var visitor = Bucket("global", await _gateway.MarkedAsync("GET", AccountBar), permits: 5);
        var network = Bucket("global", await _gateway.MarkedAsync("POST", Login), permits: 5);

        visitor.PartitionKey.Should().StartWith("v7:visitor-account-bar:");
        network.PartitionKey.Should().Be(RateLimitSubject.Address(OfficeNetwork).Key(Prefix));
        Holds(visitor).Should().Be(Holds(network)).And.Be(5);
    }

    [Fact]
    public async Task AnAccountBarWhoseIdentityDoesNotVerify_IsAVisitors()
    {
        var context = await _gateway.MarkedAsync("GET", AccountBar, identity: "not-an-identity");

        GatewayCaller.Of(context).Person.Should().BeNull();
        Bucket("global", context).PartitionKey.Should().StartWith("v7:visitor-account-bar:");
    }

    [Fact]
    public async Task OnlyTheAccountBar_CountsAVisitorApart()
    {
        foreach (var (method, path) in new[] { ("GET", EndSession), ("POST", Refresh), ("POST", EndSession), ("POST", LogoutCookie), ("POST", Login), ("GET", "/api/v1/Auth/me") })
        {
            BrowserRequestBarrier.CountedApart(await _gateway.MarkedAsync(method, path)).Should().BeNull("{0} {1} is no account bar", method, path);
        }
    }

    #endregion

    #region T-D9: a sign-out sent from another site, on the person's partition apart

    [Fact]
    public async Task AtTheApi_ANavigationFromAnotherSiteToSignOut_WithAVerifiedIdentity_CountsOnThePersonsPartitionApart()
    {
        await using var host = await StartApiAsync(browserRequestBarrier: true);
        var alice = ApiIdentity();
        var fromAnotherSite = new[] { ("Sec-Fetch-Mode", "navigate"), ("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Dest", "document") };
        var fromTheSameSite = new[] { ("Sec-Fetch-Mode", "navigate"), ("Sec-Fetch-Site", "same-site"), ("Sec-Fetch-Dest", "document") };

        for (var i = 0; i < TokenPermits; i++)
        {
            (await SendAsync(host, "GET", EndSession + "?client_id=app", alice, headers: fromAnotherSite)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        }

        (await SendAsync(host, "GET", EndSession + "?client_id=app", alice, headers: fromAnotherSite)).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests, "the person's partition apart is full");
        (await SendAsync(host, "GET", EndSession + "?client_id=app", alice, headers: fromTheSameSite)).StatusCode
            .Should().NotBe(HttpStatusCode.TooManyRequests, "a page on another site fills that partition, never the person's own");
        (await SendAsync(host, "GET", EndSession + "?client_id=app", ApiIdentity(), headers: fromAnotherSite)).StatusCode
            .Should().NotBe(HttpStatusCode.TooManyRequests, "nor another person's");
        (await SendAsync(host, "GET", EndSession + "?client_id=app", identity: null, headers: fromAnotherSite)).StatusCode
            .Should().NotBe(HttpStatusCode.TooManyRequests, "nor the network's partition apart");
    }

    [Fact]
    public async Task AtTheGateway_ANavigationFromAnotherSiteToSignOut_WithAVerifiedIdentity_CountsOnThePersonsPartitionApart()
    {
        var alice = Guid.NewGuid();
        var context = BrowserRequest("GET", EndSession, mode: "navigate", site: "cross-site", dest: "document", identity: IdentityOf(alice));

        await GatewayBarrier().InvokeAsync(context);
        await _gateway.MarkAsync(context);

        BrowserRequestBarrier.CountedApart(context).Should().Be("cross-site-navigation");
        Bucket("token", context).PartitionKey.Should().Be($"v7:cross-site-navigation:sub:{alice}");
        Bucket("global", context).PartitionKey.Should().Be($"v7:cross-site-navigation:sub:{alice}");
    }

    #endregion

    #region T-D10: sixty people behind one /64 (Q1)

    [Fact]
    public async Task AtTheApi_SixtyPeopleBehindOneSlash64_EachHaveTheTokenNumber()
    {
        await using var host = await StartApiAsync();

        // Sixty people, three each: 180, above the 150 the network's /48 would allow (50 x 3).
        for (var person = 0; person < 60; person++)
        {
            var identity = ApiIdentity();
            var address = $"2001:db8:5:1::{person + 1:x}";
            for (var i = 0; i < TokenPermits; i++)
            {
                (await SendAsync(host, "POST", Refresh, identity, address: address)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests, "person {0}", person);
            }

            (await SendAsync(host, "POST", Refresh, identity, address: address)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "and only those: person {0}", person);
        }
    }

    [Theory]
    [InlineData("GET", AccountBar, "api")]
    [InlineData("POST", Refresh, "token")]
    [InlineData("POST", EndSession, "auth")]
    [InlineData("GET", EndSession, "global")]
    public async Task AtTheGateway_SixtyPeopleBehindOneSlash64_EachHaveTheNetworksNumbers(string method, string path, string bucket)
    {
        using var limiter = PartitionedRateLimiter.Create<HttpContext, string>(context => Bucket(bucket, context, permits: 3));

        for (var person = 0; person < 60; person++)
        {
            var context = await _gateway.MarkedAsync(method, path, identity: IdentityOf(Guid.NewGuid()));
            for (var i = 0; i < 3; i++)
            {
                (await limiter.AcquireAsync(context)).IsAcquired.Should().BeTrue("person {0} has the network's numbers in {1}", person, bucket);
            }

            limiter.AttemptAcquire(context).IsAcquired.Should().BeFalse("and only those");
        }
    }

    #endregion

    #region The API's host

    private static async Task<FirstPartyHost> StartApiAsync(int tokenPermits = TokenPermits, bool signInAllowance = false, bool browserRequestBarrier = false)
    {
        var host = await FirstPartyHost.StartAsync(
            [FirstPartyHost.ConsoleApp, FirstPartyHost.AccountsApp],
            cookieEnabled: false,
            configureIdp: settings => settings.AccountsBaseUrl = FirstPartyHost.AccountsApp,
            configureRateLimiter: options => Policies(options, tokenPermits),
            signInAllowance: signInAllowance ? new BotDefenseSettings() : null,
            browserRequestBarrier: browserRequestBarrier);

        // What each handler answers when the limiter lets it run: these tests are about the limiter.
        host.Sender.Setup(s => s.Send(It.IsAny<RefreshTokenCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<TokenResponse>)AuthErrors.InvalidClient);
        host.Sender.Setup(s => s.Send(It.IsAny<EndSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<EndSessionResult>)AuthErrors.InvalidClient);
        host.Sender.Setup(s => s.Send(It.IsAny<ConfirmEndSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Success>)Result.Success);
        return host;
    }

    /// <summary>The two policies these endpoints name, and the API's rejection handler, as Program.cs registers them.</summary>
    private static void Policies(RateLimiterOptions options, int tokenPermits)
    {
        var wide = new RateLimitWideLayer();
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy("token", httpContext =>
            TokenRequestClass.Of(httpContext).Partition(
                0,
                RateLimitAddress.Parse(httpContext.ResolveClientAddress().Address),
                wide,
                "token",
                perAddress: () => new FixedWindowBudget(tokenPermits, 60),
                perApplication: () => new FixedWindowBudget(1000, 60)));
        options.AddPolicy("login", httpContext =>
            SignInAdmission.Of(httpContext) is { } signIn
                ? signIn.Partition(0)
                : RateLimitSubject.Caller(httpContext, RateLimitAddress.Parse(httpContext.ResolveClientAddress().Address))
                    .FixedWindow("v0:", wide, "login", () => new FixedWindowBudget(20, 60).Options()));
        options.OnRejected = RateLimitRefusal.OnRejected;
    }

    /// <summary>
    /// A request as a browser sends it: the sign-on cookie, and the identity when given; each endpoint's
    /// Origin where its action asks for one.
    /// </summary>
    private static Task<HttpResponseMessage> SendAsync(
        FirstPartyHost host,
        string method,
        string path,
        string? identity,
        string? origin = null,
        string address = Office,
        string body = "{}",
        IEnumerable<(string Name, string Value)>? headers = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST")
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        origin ??= method == "POST" ? (path == EndSession ? FirstPartyHost.AccountsApp : FirstPartyHost.ConsoleApp) : null;
        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        request.ForwardedFor(address);
        request.Headers.TryAddWithoutValidation("Cookie", identity is null ? "auth_idp=a-session" : $"auth_idp=a-session; {RateLimitIdentity.CookieName}={identity}");
        foreach (var (name, value) in headers ?? [])
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return host.Client.SendAsync(request);
    }

    /// <summary>A new person's identity, as the API's hosts here sign it.</summary>
    private static string ApiIdentity() =>
        FirstPartyHost.Signer.GenerateRateLimitIdentity(Guid.NewGuid(), FirstPartyHost.MintedIdpSessionEnds);

    private static HttpContext CurrentRequest(FirstPartyHost host) =>
        host.Services.GetRequiredService<IHttpContextAccessor>().HttpContext!;

    #endregion

    #region The gateway's buckets

    /// <summary>An identity of <paramref name="person"/>, as the API signs it with the key the gateway pulled.</summary>
    private string IdentityOf(Guid person) => _tokens.Service.GenerateRateLimitIdentity(person, DateTime.UtcNow.AddHours(10));

    /// <summary>
    /// A bucket as the gateway builds it (<see cref="GatewayBuckets"/>), for a client on the office's network, with
    /// every limit at <paramref name="permits"/> a minute and settings version 7.
    /// </summary>
    private RateLimitPartition<string> Bucket(string scope, HttpContext context, int permits = 100) =>
        GatewayBuckets.Of(scope, context, OfficeNetwork, _wide, permits);

    /// <summary>How many requests a fresh window of <paramref name="partition"/> lets through.</summary>
    private static int Holds(RateLimitPartition<string> partition)
    {
        using var limiter = partition.Factory(partition.PartitionKey);
        var held = 0;
        while (held < 1000 && limiter.AttemptAcquire().IsAcquired)
        {
            held++;
        }

        return held;
    }

    /// <summary>The gateway's barrier as its Program.cs wires it, over a CORS policy that allows the console.</summary>
    private static BrowserRequestBarrierMiddleware GatewayBarrier() => new(
        _ => Task.CompletedTask,
        new BrowserRequestBarrierOptions
        {
            IsStatic = context => context.Request.Path.StartsWithSegments("/uploads"),
            IsNavigableFromOtherSites = context => CrossSiteNavigationTargets.Contains(context.Request),
            ClientNetwork = context => RateLimitAddress.From(context.Connection.RemoteIpAddress).Network,
            Refuse = BrowserRequestBarrier.RecordRefusal,
        },
        new OneCorsPolicy(new CorsPolicyBuilder().WithOrigins(FirstPartyHost.ConsoleApp).Build()),
        TestRefusalTally.New(),
        NullLogger<BrowserRequestBarrierMiddleware>.Instance);

    private static HttpContext BrowserRequest(string method, string path, string mode, string site, string dest, string? identity)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("auth.example.com");
        context.Request.Path = path;
        context.Request.Headers[BrowserRequestRule.ModeHeader] = mode;
        context.Request.Headers[BrowserRequestRule.SiteHeader] = site;
        context.Request.Headers[BrowserRequestRule.DestHeader] = dest;
        if (identity is not null)
        {
            context.Request.Headers.Cookie = $"{RateLimitIdentity.CookieName}={identity}";
        }

        return context;
    }

    private sealed class OneCorsPolicy(CorsPolicy policy) : ICorsPolicyProvider
    {
        public Task<CorsPolicy?> GetPolicyAsync(HttpContext context, string? policyName) => Task.FromResult<CorsPolicy?>(policy);
    }

    #endregion
}
