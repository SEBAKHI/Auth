using System.Net;
using System.Text;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Authorize;
using Auth.Application.Features.Authentication.EndSession;
using Auth.Application.Features.Authentication.ExternalLogin;
using Auth.Application.Features.Authentication.LogoutWithRefreshCookie;
using Auth.Application.Features.Authentication.RefreshToken;
using Auth.Application.Features.Organizations.OrganizationSetup;
using Auth.Application.Features.Users.GetAccountBar;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Application.Interfaces;
using Auth.Shared.Http.ErrorContract;
using Auth.Shared.RateLimiting;
using Auth_API.Common;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Authentication.FirstParty;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.RateLimiting;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-326 B2 on the REAL <c>AuthController</c>, with the limiter where Program.cs puts it and the
/// policies registered as Program.cs registers them, with small numbers: since PR E, authorize and its
/// resume counted in their handler instead of on the network (T-E5, T-E7), the session endpoints on the
/// <c>token</c> policy (T-C3), the reads the exemption list names next to what stays on
/// <c>sign-in-page</c> (T-C4), and each new refusal as the limiter's one answer, naming its policy (T-C8).
/// </summary>
/// <remarks>
/// Which endpoint names which policy, across every controller and every endpoint Program.cs maps,
/// is <see cref="Configuration.RateLimitPolicyCoverageTests"/>; the policy bodies in Program.cs,
/// <see cref="Configuration.RateLimitSubjectGuardTests"/>. That the session endpoints never touch
/// an application's budget is shown with the real classification in
/// <see cref="Authentication.TokenBudgetPerApplicationTests"/>.
/// </remarks>
public sealed class AnonymousEndpointPolicyEndpointTests
{
    private const string Authorize = "/api/v1/Auth/authorize?response_type=code&client_id=a-client";
    private const string ResumeAuthorize = "/api/v1/Auth/authorize/resume?client_id=a-client&auth_request=a-handle";
    private const string Refresh = "/api/v1/Auth/refresh";
    private const string EndSession = "/api/v1/Auth/end-session";
    private const string LogoutCookie = "/api/v1/Auth/logout/cookie";
    private const string Token = "/api/v1/auth/token";
    private const string ExternalProviders = "/api/v1/Auth/external-providers";
    private const string ExternalNonce = "/api/v1/Auth/external-nonce";
    private const string AccountBar = "/api/v1/Auth/account-bar";
    private const string OrganizationSetup = "/api/v1/Auth/organization-setup";

    private const string Office = "203.0.113.40";

    private const int LoginPermits = 2;
    private const int TokenPermits = 3;
    private const int SignInPagePermits = 3;

    /// <summary>Two minutes of two sign-in attempts a minute: R1's number is four in 120 s.</summary>
    private static readonly TimeSpan RequestLifetime = TimeSpan.FromMinutes(2);

    private const int AuthorizeCeiling = 4;

    #region T-E5 and T-E7: authorize and its resume, counted in their handler (OI-326 PR E)

    /// <summary>
    /// T-E7: neither endpoint counts on its network any longer (owner, row 473): many more requests from one
    /// network than any number here, each answered by its handler, none refused by a window. Deliberate
    /// break: give the resume a policy again; red.
    /// </summary>
    [Theory]
    [InlineData(Authorize)]
    [InlineData(ResumeAuthorize)]
    public async Task NeitherAuthorizeNorItsResume_CountsOnItsNetwork(string path)
    {
        await using var host = await StartAsync();

        for (var i = 0; i < 5 * AuthorizeCeiling; i++)
        {
            (await SendAsync(host, HttpMethod.Get, path, Office)).StatusCode
                .Should().Be(HttpStatusCode.BadRequest, "request {0} is its handler's to answer: no window counts it", i + 1);
        }

        Warnings(host).Should().BeEmpty();
    }

    /// <summary>
    /// T-E5 at the endpoint: a pending request R1 refused gets the limiter's own refusal, with a wait until
    /// the oldest pending request of its full layer expires, and the line names that layer.
    /// </summary>
    [Theory]
    [InlineData(false, "limiter authorize,")]
    [InlineData(true, "limiter authorize/48,")]
    public async Task Authorize_APendingRequestR1Refuses_IsTheLimitersRefusal_UntilItsOldestExpires(bool onWideLayer, string named)
    {
        await using var host = await StartAsync();
        var now = DateTime.UtcNow;
        host.Sender.Setup(s => s.Send(It.IsAny<AuthorizeCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => (ErrorOr<AuthorizeResult>)RefusePending(host, new PendingRequestRefusal(now.AddSeconds(95), onWideLayer), now));

        await ShouldBeTheLimitersRefusalAsync(await SendAsync(host, HttpMethod.Get, Authorize, Office), waitSeconds: 95);
        Warnings(host).Should().ContainSingle(line => line.Contains(named) && line.Contains("client 203.0.113.40"));
    }

    /// <summary>
    /// T-E7 at the endpoint: every code a live session is issued counts on its person, here at a resume.
    /// The login policy's number of codes passes; the next is the limiter's own refusal with a wait until the
    /// login window ends (owner, row 487), and another person still has a budget of their own.
    /// </summary>
    [Fact]
    public async Task ACodePastItsPersonsBudget_IsTheLimitersRefusal_UntilTheWindowEnds_AndAnotherPersonHasTheirOwn()
    {
        // The budget's clock stands still, so its window cannot end between the requests.
        var clock = new AdjustableTimeProvider();
        clock.Advance(TimeSpan.Zero);
        await using var host = await StartAsync(codeClock: clock);
        var person = Guid.NewGuid();
        var another = Guid.NewGuid();
        host.Sender.Setup(s => s.Send(It.IsAny<ResumeAuthorizationCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ResumeAuthorizationCommand command, CancellationToken _) =>
            {
                var code = Limits(host).TakeCode(command.ClientId == "another-client" ? another : person);
                return code.IsError ? code.Errors : new AuthorizeResult { RedirectUrl = "https://app.example.com/callback?code=a-code" };
            });

        for (var i = 0; i < LoginPermits; i++)
        {
            (await SendAsync(host, HttpMethod.Get, ResumeAuthorize, Office)).StatusCode
                .Should().Be(HttpStatusCode.Redirect, "code {0} is within the person's budget", i + 1);
        }

        var refused = await SendAsync(host, HttpMethod.Get, ResumeAuthorize, Office);
        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await FirstPartyHost.ProblemCodeAsync(refused)).Should().Be(TransportErrorCodes.RateLimited);
        int.Parse(refused.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture)
            .Should().BeInRange(1, 60, "until the person's login window of 60 s ends");
        Warnings(host).Should().ContainSingle(line => line.Contains("limiter authorize-code,"));

        (await SendAsync(host, HttpMethod.Get, ResumeAuthorize.Replace("a-client", "another-client"), Office)).StatusCode
            .Should().Be(HttpStatusCode.Redirect, "another person has a budget of their own");
    }

    #endregion

    #region T-C3: the session endpoints on token

    [Theory]
    [InlineData("POST", Refresh)]
    [InlineData("GET", EndSession)]
    [InlineData("POST", LogoutCookie)]
    public async Task EachSessionEndpoint_CountsOnItsNetwork_AtTheTokenNumber(string method, string path)
    {
        await using var host = await StartAsync();
        for (var i = 0; i < TokenPermits; i++)
        {
            (await SendAsync(host, new HttpMethod(method), path, Office)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        }

        await ShouldBeTheLimitersRefusalAsync(await SendAsync(host, new HttpMethod(method), path, Office), waitSeconds: 60);
        Warnings(host).Should().ContainSingle(line => line.Contains("limiter token,") && line.Contains($"client {Office}"));

        (await SendAsync(host, new HttpMethod(method), path, "198.51.100.40")).StatusCode
            .Should().NotBe(HttpStatusCode.TooManyRequests, "another network has its own allowance");
    }

    [Fact]
    public async Task TheSessionEndpoints_AndTheTokenEndpoint_ShareTheNetworksOneAllowance()
    {
        await using var host = await StartAsync();

        (await SendAsync(host, HttpMethod.Post, Refresh, Office)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        (await SendAsync(host, HttpMethod.Get, EndSession, Office)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        (await SendAsync(host, HttpMethod.Post, LogoutCookie, Office)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);

        (await TokenAsync(host, Office)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests,
            "a server's renewals and sign-outs are one allowance of its network");
    }

    #endregion

    #region T-C4: the exempt reads

    [Fact]
    public async Task TheExemptReads_AnswerPastAnyNumber_WhileWhatStaysOnTheSignInPage_IsRefusedAfterIts()
    {
        await using var host = await StartAsync();
        for (var i = 0; i < SignInPagePermits * 10; i++)
        {
            (await SendAsync(host, HttpMethod.Get, ExternalProviders, Office)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await SendAsync(host, HttpMethod.Post, ExternalNonce, Office)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await SendAsync(host, HttpMethod.Get, AccountBar, Office, FirstPartyHost.AccountsApp)).StatusCode
                .Should().Be(HttpStatusCode.Unauthorized, "no sign-on cookie: answered, never refused");
        }

        for (var i = 0; i < SignInPagePermits; i++)
        {
            (await SendAsync(host, HttpMethod.Get, OrganizationSetup, Office)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        }

        await ShouldBeTheLimitersRefusalAsync(await SendAsync(host, HttpMethod.Get, OrganizationSetup, Office), waitSeconds: 60);
        Warnings(host).Should().ContainSingle(line => line.Contains("limiter sign-in-page,"));
    }

    #endregion

    #region T-C8: one answer

    [Fact]
    public async Task EachNewRefusal_IsTheLimitersOneAnswer_HeaderForHeader()
    {
        await using var host = await StartAsync();

        // The reference: a policy B2 did not change, refused by its window.
        for (var i = 0; i < SignInPagePermits; i++)
        {
            await SendAsync(host, HttpMethod.Get, OrganizationSetup, Office);
        }

        var reference = await AnswerOf(await SendAsync(host, HttpMethod.Get, OrganizationSetup, Office));

        // R1 (OI-326 PR E): its refusal is decided in the handler, here with a wait of 120 s.
        var now = DateTime.UtcNow;
        host.Sender.Setup(s => s.Send(It.IsAny<AuthorizeCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => (ErrorOr<AuthorizeResult>)RefusePending(host, new PendingRequestRefusal(now.AddSeconds(120), false), now));
        var authorize = await AnswerOf(await SendAsync(host, HttpMethod.Get, Authorize, Office));

        for (var i = 0; i < TokenPermits; i++)
        {
            await SendAsync(host, HttpMethod.Post, Refresh, Office);
        }

        var refresh = await AnswerOf(await SendAsync(host, HttpMethod.Post, Refresh, Office));
        var endSession = await AnswerOf(await SendAsync(host, HttpMethod.Get, EndSession, Office));
        var logout = await AnswerOf(await SendAsync(host, HttpMethod.Post, LogoutCookie, Office));

        reference.Status.Should().Be(429);
        authorize.Should().BeEquivalentTo(reference with { RetryAfter = "120" }, "the same answer, with the wait of its own window");
        refresh.Should().BeEquivalentTo(reference);
        endSession.Should().BeEquivalentTo(reference);
        logout.Should().BeEquivalentTo(reference);
    }

    #endregion

    #region Host

    /// <summary>The policies these endpoints name, and the API's rejection handler, as Program.cs registers them.</summary>
    private static void Policies(RateLimiterOptions options)
    {
        var wide = new RateLimitWideLayer();
        RateLimitSubject Caller(HttpContext httpContext) =>
            RateLimitSubject.Caller(httpContext, RateLimitAddress.Parse(httpContext.ResolveClientAddress().Address));

        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy("token", httpContext =>
            TokenRequestClass.Of(httpContext).Partition(
                0,
                RateLimitAddress.Parse(httpContext.ResolveClientAddress().Address),
                wide,
                "token",
                perAddress: () => new FixedWindowBudget(TokenPermits, 60),
                perApplication: () => new FixedWindowBudget(1000, 60)));
        options.AddPolicy("sign-in-page", httpContext =>
            Caller(httpContext).FixedWindow("v0:", wide, "sign-in-page", () => new FixedWindowBudget(SignInPagePermits, 60).Options()));
        options.OnRejected = RateLimitRefusal.OnRejected;
    }

    private static async Task<FirstPartyHost> StartAsync(TimeProvider? codeClock = null)
    {
        var host = await FirstPartyHost.StartAsync(
            [FirstPartyHost.ConsoleApp, FirstPartyHost.AccountsApp],
            cookieEnabled: false,
            // The account bar answers the accounts app only.
            configureIdp: settings => settings.AccountsBaseUrl = FirstPartyHost.AccountsApp,
            configureRateLimiter: Policies,
            authorizationNumbers: () => AuthorizationRequestCeiling.For(new FixedWindowBudget(LoginPermits, 60), RequestLifetime),
            loginNumbers: () => new FixedWindowBudget(LoginPermits, 60),
            codeClock: codeClock);

        // What each handler answers when the limiter lets it run: these tests are about the limiter.
        host.Sender.Setup(s => s.Send(It.IsAny<AuthorizeCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<AuthorizeResult>)AuthErrors.InvalidClient);
        host.Sender.Setup(s => s.Send(It.IsAny<ResumeAuthorizationCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<AuthorizeResult>)AuthErrors.InvalidClient);
        host.Sender.Setup(s => s.Send(It.IsAny<RefreshTokenCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<TokenResponse>)AuthErrors.InvalidClient);
        host.Sender.Setup(s => s.Send(It.IsAny<EndSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<EndSessionResult>)AuthErrors.InvalidClient);
        host.Sender.Setup(s => s.Send(It.IsAny<LogoutWithRefreshCookieCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<LogoutWithRefreshCookieResult>)AuthErrors.InvalidClient);
        host.Sender.Setup(s => s.Send(It.IsAny<GetExternalProvidersQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<IReadOnlyList<ExternalAuthProviderResponse>>)new List<ExternalAuthProviderResponse>());
        host.Sender.Setup(s => s.Send(It.IsAny<IssueExternalNonceCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<ExternalNonceResult>)new ExternalNonceResult("a-nonce", "a-cookie-value"));
        host.Sender.Setup(s => s.Send(It.IsAny<GetAccountBarQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<AccountBarResult>)AccountBarResult.SignIn);
        host.Sender.Setup(s => s.Send(It.IsAny<GetOrganizationSetupQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<OrganizationSetupStateResult>)AuthErrors.InvalidClient);
        return host;
    }

    private static Task<HttpResponseMessage> SendAsync(
        FirstPartyHost host, HttpMethod method, string path, string address, string origin = FirstPartyHost.ConsoleApp)
    {
        var request = new HttpRequestMessage(method, path);
        if (method == HttpMethod.Post)
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        request.Headers.TryAddWithoutValidation("Origin", origin);
        request.ForwardedFor(address);
        return host.Client.SendAsync(request);
    }

    /// <summary>A token request the controller answers without the mediator (an unsupported grant).</summary>
    private static Task<HttpResponseMessage> TokenAsync(FirstPartyHost host, string address)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Token)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "unknown_grant" })
        };
        request.ForwardedFor(address);
        return host.Client.SendAsync(request);
    }

    /// <summary>The limiter's own refusal: the status, the transport code, the window's wait, and nothing issued.</summary>
    private static async Task ShouldBeTheLimitersRefusalAsync(HttpResponseMessage response, int waitSeconds)
    {
        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        (await FirstPartyHost.ProblemCodeAsync(response)).Should().Be(TransportErrorCodes.RateLimited);
        response.Headers.TryGetValues("Retry-After", out var wait).Should().BeTrue();
        wait!.Single().Should().Be(waitSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "the window's length, as the window's own refusal says");
        FirstPartyHost.SetCookies(response).Should().BeEmpty("a refused request issues nothing");
    }

    /// <summary>A refusal as a client sees it, apart from the wait: one answer per refusal, whichever window ran out.</summary>
    private sealed record Answer(int Status, List<string> Headers, string RetryAfter, string Body);

    /// <summary>
    /// Status, headers but the date and the wait, the wait, and the problem without its trace id and
    /// its instance, the path each answer names.
    /// </summary>
    private static async Task<Answer> AnswerOf(HttpResponseMessage response)
    {
        var headers = response.Headers.Concat(response.Content.Headers)
            .Where(header => !string.Equals(header.Key, "Date", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(header.Key, "Retry-After", StringComparison.OrdinalIgnoreCase))
            .Select(header => $"{header.Key}: {string.Join(",", header.Value)}")
            .OrderBy(line => line, StringComparer.Ordinal)
            .ToList();
        var problem = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        problem.Remove("traceId");
        problem.Remove("instance");
        return new Answer(
            (int)response.StatusCode,
            headers,
            response.Headers.TryGetValues("Retry-After", out var wait) ? wait.Single() : "",
            problem.ToJsonString());
    }

    /// <summary>The limits of the request the host is serving: what the handler would ask (OI-326 PR E).</summary>
    private static IAuthorizationRequestLimits Limits(FirstPartyHost host) =>
        host.Services.GetRequiredService<IHttpContextAccessor>().HttpContext!.RequestServices.GetRequiredService<IAuthorizationRequestLimits>();

    /// <summary>What the handler does when the database refused its pending request: the limits answer for it.</summary>
    private static ErrorOr.Error RefusePending(FirstPartyHost host, PendingRequestRefusal refusal, DateTime now)
    {
        var limits = Limits(host);
        return limits.RefusePending(limits.PendingCeiling(now).Value, refusal, now);
    }

    private static IReadOnlyCollection<string> Warnings(FirstPartyHost host) =>
        host.Warnings.Where(line => line.StartsWith("Rate limit refused", StringComparison.Ordinal)).ToList();

    #endregion
}
