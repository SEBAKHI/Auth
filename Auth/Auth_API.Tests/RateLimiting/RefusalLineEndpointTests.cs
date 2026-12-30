using System.Net;
using System.Text;
using System.Threading.RateLimiting;
using Auth.Application.Behaviors;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Authorize;
using Auth.Application.Features.Authentication.ChangePassword;
using Auth.Application.Features.Authentication.EndSession;
using Auth.Application.Features.Authentication.StepUpTwoFactor;
using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using Auth.Shared.Diagnostics;
using Auth.Shared.RateLimiting;
using Auth_API.Common;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Authentication.FirstParty;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// What an operator reads of a refusal, on the real controllers behind the real pieces (OI-288): each of the three that
/// refuse a request, the limiter, the browser request barrier and the gateway-token check, writes the first refusal of
/// its minute and counts the rest; and a limit's line names the person whose own allowance ran out, or says
/// <c>none</c> where it was a network's or the process's own ceiling, also for somebody signed in.
/// </summary>
/// <remarks>
/// Deliberate breaks, each seen red here: one of the three not asking the counter; the person left out; the person
/// named at a ceiling of the process; the token check counting an IPv6 caller by its whole address.
/// </remarks>
public sealed class RefusalLineEndpointTests
{
    private const string Login = "/api/v1/Auth/login";
    private const string StepUp = "/api/v1/auth/2fa/step-up";
    private const string ChangePassword = "/api/v1/Auth/change-password";
    private const string Authorize = "/api/v1/Auth/authorize";
    private const string EndSession = "/api/v1/Auth/end-session";
    private const string Images = "/api/v1/images";
    private const string Network = "203.0.113.7";

    private static readonly Guid Person = Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff");

    #region Each of the three that refuse asks the one counter

    [Fact]
    public async Task TheLimiter_WritesOneLineAMinute_AndTheCountOfTheRest()
    {
        await using var host = await StartAsync(loginPermits: 1);
        host.Sender.Setup(s => s.Send(It.IsAny<StepUpTwoFactorCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Success>)TwoFactorErrors.ChallengeInvalid);
        (await SendAsync(host, "POST", StepUp, asUser: Person)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);

        await FiveRefusalsAsync(host, HttpStatusCode.TooManyRequests, () => SendAsync(host, "POST", StepUp, asUser: Person),
            $"Rate limit refused POST api/v{{version:apiVersion}}/auth/2fa/step-up: limiter login, client {Network}, person {Person}, retry after 60s",
            $"Rate limit refused by limiter login: 4 more within a minute, person {Person}");
    }

    [Fact]
    public async Task TheBrowserRequestBarrier_WritesOneLineAMinute_AndTheCountOfTheRest()
    {
        await using var host = await StartAsync();

        var line = await FiveRefusalsAsync(host, HttpStatusCode.Forbidden, () => SendAsync(host, "POST", Login, headers:
        [
            ("Origin", "https://elsewhere.example.org"), ("Sec-Fetch-Mode", "no-cors"), ("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Dest", "empty")
        ]));

        line.First.Should().StartWith("Browser request refused").And.Contain(Network);
        line.Count.Should().StartWith("Browser request refused by rule ").And.EndWith($": 4 more within a minute, client {Network}");
    }

    [Theory]
    [InlineData(null, "Missing gateway token header", Socket, Socket)]
    [InlineData("another", "Invalid gateway token", Socket, Socket)]
    // An IPv6 caller is its /64, as a limit counts it.
    [InlineData(null, "Missing gateway token header", "2001:db8:7:1::20", "2001:db8:7:1::/64")]
    public async Task TheGatewayTokenCheck_WritesOneLineAMinute_AndTheCountOfTheRest(
        string? presented, string reason, string socket, string client)
    {
        await using var host = await StartAsync(socket: socket, gateway: new GatewaySettings { ValidationEnabled = true, ExpectedToken = "the-expected-one" });
        (string, string)[] headers = presented is null ? [] : [(new GatewaySettings().TokenHeaderName, presented)];

        await FiveRefusalsAsync(host, HttpStatusCode.Forbidden, () => SendAsync(host, "POST", Login, headers: headers),
            $"Request rejected: {reason}. Path: {Login}, IP: {socket}",
            $"Request rejected: {reason}: 4 more within a minute, client {client}");
    }

    #endregion

    #region The person whose allowance ran out

    [Fact]
    public async Task ACodeRefused_NamesThePersonItWasFor()
    {
        await using var host = await StartAsync(loginPermits: 1);
        host.Sender.Setup(s => s.Send(It.IsAny<AuthorizeCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var code = OfTheRequest<IAuthorizationRequestLimits>(host).TakeCode(Person);
                return code.IsError ? code.Errors : new AuthorizeResult { RedirectUrl = "https://app.example.com/callback?code=a-code" };
            });

        await EventuallyRefusedAsync(() => SendAsync(host, "GET", Authorize + "?client_id=app"));

        OnlyLine(host).Should().Contain($"limiter authorize-code, client {Network}, person {Person}, ");
    }

    [Fact]
    public async Task ASignOutRefused_NamesThePersonOfTheRateLimitIdentity()
    {
        await using var host = await StartAsync(tokenPermits: 1);
        var identity = FirstPartyHost.Signer.GenerateRateLimitIdentity(Person, FirstPartyHost.MintedIdpSessionEnds);

        await EventuallyRefusedAsync(() => SendAsync(host, "GET", EndSession + "?client_id=app",
            headers: [("Cookie", $"auth_idp=a-session; {RateLimitIdentity.CookieName}={identity}")]));

        OnlyLine(host).Should().Contain($"limiter token, client {Network}, person {Person}, ");
    }

    #endregion

    #region Nobody's own allowance

    [Fact]
    public async Task ANetworksAllowance_NamesNobody()
    {
        await using var host = await StartAsync(tokenPermits: 1);

        await EventuallyRefusedAsync(() => SendAsync(host, "GET", EndSession + "?client_id=app"));

        OnlyLine(host).Should().Contain($"limiter token, client {Network}, person none, ");
    }

    /// <summary>Other people's uploads fill the process's places, so the signed-in person refused there is not named.</summary>
    [Fact]
    public async Task TheUploadCeiling_NamesNobody_AlsoForSomebodySignedIn()
    {
        await using var host = await StartAsync();

        var refused = await SendAsync(host, "POST", Images, asUser: Person, mediaType: "multipart/form-data");

        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "the places are taken");
        OnlyLine(host).Should().Contain($"limiter image-upload, client {Network}, person none, retry after 5s");
    }

    [Fact]
    public async Task TheArgon2idGate_NamesNobody_AlsoForSomebodySignedIn()
    {
        await using var gate = await FullArgon2idGate.CreateAsync();
        await using var host = await StartAsync(argon2idGate: gate.Gate);
        host.Sender.Setup(s => s.Send(It.IsAny<ChangePasswordCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<Success>> request, CancellationToken cancellationToken) =>
                new Argon2idGateBehavior<ChangePasswordCommand, ErrorOr<Success>>(gate.Gate, host.CapacityRefusalOfTheRequest)
                    .Handle((ChangePasswordCommand)request, _ => Task.FromResult<ErrorOr<Success>>(Result.Success), cancellationToken));

        var refused = await SendAsync(host, "POST", ChangePassword, asUser: Person,
            body: """{"currentPassword":"the current one","newPassword":"a new long password","confirmNewPassword":"a new long password"}""");

        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        OnlyLine(host).Should().Contain($"limiter argon2id, client {Network}, person none, retry after 1s");
    }

    #endregion

    #region Arrange

    /// <summary>The address every connection comes from; the client's own is in the header the gateway forwards.</summary>
    private const string Socket = "198.51.100.20";

    private static Task<FirstPartyHost> StartAsync(
        int loginPermits = 20, int tokenPermits = 100, string socket = Socket, GatewaySettings? gateway = null, IArgon2idGate? argon2idGate = null) =>
        FirstPartyHost.StartAsync(
            [FirstPartyHost.ConsoleApp, FirstPartyHost.AccountsApp],
            cookieEnabled: false,
            configureRateLimiter: options => Policies(options, loginPermits, tokenPermits),
            signInAllowance: new BotDefenseSettings(),
            browserRequestBarrier: true,
            socket: IPAddress.Parse(socket),
            gateway: gateway,
            authorizationNumbers: () => new FixedWindowBudget(1000, 3600),
            loginNumbers: () => new FixedWindowBudget(loginPermits, 60),
            // The code budget's window stands still, so it cannot end between a test's requests.
            codeClock: new SteppingTimerClock(DateTimeOffset.UnixEpoch),
            argon2idGate: argon2idGate);

    /// <summary>The policies of the endpoints these tests call, as Program.cs registers them, at the tests' numbers.</summary>
    private static void Policies(RateLimiterOptions options, int loginPermits, int tokenPermits)
    {
        var wide = new RateLimitWideLayer();
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy("login", httpContext =>
            SignInAdmission.Of(httpContext) is { } signIn
                ? signIn.Partition(0)
                : RateLimitSubject.Caller(httpContext, RateLimitAddress.Parse(httpContext.ResolveClientAddress().Address))
                    .FixedWindow("v0:", wide, "login", () => new FixedWindowBudget(loginPermits, 60).Options()));
        options.AddPolicy("token", httpContext =>
            TokenRequestClass.Of(httpContext).Partition(
                0,
                RateLimitAddress.Parse(httpContext.ResolveClientAddress().Address),
                wide,
                "token",
                perAddress: () => new FixedWindowBudget(tokenPermits, 60),
                perApplication: () => new FixedWindowBudget(1000, 60)));
        // The process's own ceiling, every place of it taken by somebody else's upload.
        options.AddPolicy("image-upload", _ => RateLimitPartition.Get("v0:image-upload", _ =>
        {
            var ceiling = new ConcurrencyLimiter(new ConcurrencyLimiterOptions { PermitLimit = 1, QueueLimit = 0 });
            ceiling.AttemptAcquire().IsAcquired.Should().BeTrue();
            return ceiling;
        }));
        options.OnRejected = RateLimitRefusal.OnRejected;
    }

    private static T OfTheRequest<T>(FirstPartyHost host) where T : notnull =>
        host.Services.GetRequiredService<IHttpContextAccessor>().HttpContext!.RequestServices.GetRequiredService<T>();

    private static Task<HttpResponseMessage> SendAsync(
        FirstPartyHost host,
        string method,
        string path,
        Guid? asUser = null,
        string body = """{"code":"000000"}""",
        string mediaType = "application/json",
        (string Name, string Value)[]? headers = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST")
        {
            request.Content = new StringContent(body, Encoding.UTF8, mediaType);
        }

        request.ForwardedFor(Network);
        if (asUser is { } user)
        {
            request.Headers.TryAddWithoutValidation("X-Test-User", user.ToString());
        }

        foreach (var (name, value) in headers ?? [])
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return host.Client.SendAsync(request);
    }

    /// <summary>The first request is answered, and the second refused by the limiter.</summary>
    private static async Task EventuallyRefusedAsync(Func<Task<HttpResponseMessage>> send)
    {
        (await send()).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests, "the allowance is one");
        (await send()).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    private static async Task<(string First, string Count)> FiveRefusalsAsync(
        FirstPartyHost host, HttpStatusCode status, Func<Task<HttpResponseMessage>> send, string? first = null, string? count = null)
    {
        for (var i = 0; i < 5; i++)
        {
            (await send()).StatusCode.Should().Be(status, "refusal {0}", i + 1);
        }

        var line = OnlyLine(host);
        host.EndTheRefusalMinute();
        var lines = Lines(host);
        lines.Should().HaveCount(2, "the count of the other four, when the minute ends");
        lines[0].Should().Be(line);
        if (first is not null)
        {
            lines.Should().Equal(first, count);
        }

        return (lines[0], lines[1]);
    }

    private static string OnlyLine(FirstPartyHost host) => Lines(host).Should().ContainSingle("the first refusal is written, at once").Which;

    private static List<string> Lines(FirstPartyHost host) =>
        host.Warnings.Where(line => line.Contains("refused", StringComparison.Ordinal) || line.Contains("rejected", StringComparison.Ordinal)).ToList();

    #endregion
}
