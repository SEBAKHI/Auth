using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.RateLimiting;
using Auth.Shared.RateLimiting;
using Auth_API.Common;
using Auth_API.Modules.Authentication.Controllers;
using Auth_API.Modules.UserManagement.Controllers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// T-A3, T-A4 and T-A5 (OI-326), as a request meets them: authentication before the limiter, a
/// policy registered the way Program.cs registers its address-or-person policies, and endpoints
/// that carry the metadata of the real actions. One permit a window, so a second request in one
/// bucket is the one refused.
/// </summary>
/// <remarks>
/// Program.cs's own registration (each policy counts its <c>Caller</c>, and the list of actions
/// that mail another address) is pinned by <see cref="Configuration.RateLimitSubjectGuardTests"/>.
/// </remarks>
public sealed class RateLimitSubjectEndpointTests : IAsyncLifetime
{
    private const string Office = "203.0.113.7";
    private const string Home = "198.51.100.9";

    private readonly RateLimitWideLayer _wide = new();
    private IHost _host = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    // The limiter is what is under test, and it runs before authorization: the
                    // endpoints answer as soon as they are let through.
                    services.AddRouting(options => options.SuppressCheckForUnhandledSecurityMetadata = true);
                    services.AddLogging();
                    services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                        .AddScheme<AuthenticationSchemeOptions, BearerSubject>(JwtBearerDefaults.AuthenticationScheme, _ => { })
                        .AddScheme<AuthenticationSchemeOptions, BearerSubject>(MachineScheme, _ => { });
                    services.AddRateLimiter(options =>
                    {
                        // As Program.cs registers its address-or-person policies, with one permit.
                        options.AddPolicy("login", httpContext =>
                            RateLimitSubject.Caller(httpContext, RateLimitAddress.Parse(ClientIpResolver.Resolve(httpContext)), CountsOnAddress)
                                .FixedWindow("v0:", _wide, "login", () => new FixedWindowRateLimiterOptions
                                {
                                    PermitLimit = 1,
                                    Window = TimeSpan.FromHours(1),
                                    QueueLimit = 0
                                }));
                        options.OnRejected = (context, _) =>
                        {
                            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                            return ValueTask.CompletedTask;
                        };
                    });
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseRateLimiter();
                    app.UseEndpoints(endpoints =>
                    {
                        Map(endpoints, "/login", MetadataOf<AuthController>(nameof(AuthController.Login)));
                        Map(endpoints, "/step-up", MetadataOf<TwoFactorController>(nameof(TwoFactorController.StepUp)));
                        Map(endpoints, "/password-reset", MetadataOf<UsersController>(nameof(UsersController.SendPasswordReset)));
                        Map(endpoints, "/two-factor-reset", MetadataOf<UsersController>(nameof(UsersController.ResetTwoFactor)));
                        Map(endpoints, "/machine-only",
                            [new AuthorizeAttribute { AuthenticationSchemes = MachineScheme }, new EnableRateLimitingAttribute("login")]);
                        Map(endpoints, "/no-authorize", [new EnableRateLimitingAttribute("login")]);
                    });
                }))
            .StartAsync();

        _client = _host.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
        _wide.Dispose();
    }

    private const string MachineScheme = "MachineClient";

    /// <summary>The same list Program.cs keeps: signed-in actions that mail another address.</summary>
    private static readonly HashSet<(Type Controller, string Action)> MailsAnotherAddress =
    [
        (typeof(UsersController), nameof(UsersController.SendPasswordReset)),
        (typeof(UsersController), nameof(UsersController.ResetTwoFactor))
    ];

    private static bool CountsOnAddress(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action
        && MailsAnotherAddress.Contains((action.ControllerTypeInfo.AsType(), action.MethodInfo.Name));

    private static void Map(IEndpointRouteBuilder endpoints, string path, object[] metadata) =>
        endpoints.MapPost(path, () => Results.Ok()).WithMetadata(metadata);

    /// <summary>The attributes of a real action, its controller's first, as MVC lays them out.</summary>
    private static object[] MetadataOf<TController>(string action)
    {
        var method = typeof(TController).GetMethods().Single(m => m.Name == action);
        return
        [
            .. typeof(TController).GetCustomAttributes(inherit: true),
            .. method.GetCustomAttributes(inherit: true),
            new ControllerActionDescriptor
            {
                ControllerTypeInfo = typeof(TController).GetTypeInfo(),
                MethodInfo = method,
                ControllerName = typeof(TController).Name,
                ActionName = action
            }
        ];
    }

    private async Task<HttpStatusCode> PostAsync(string path, string address, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("X-Forwarded-For", address);
        if (token is not null)
        {
            request.Headers.Add("Authorization", $"Bearer {token}");
        }

        using var response = await _client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>T-A4, I1: a valid token on an endpoint anyone may call chooses no bucket.</summary>
    [Fact]
    public async Task Login_TwoValidTokensOfTwoPeople_FromOneAddress_ShareOneBucket()
    {
        typeof(AuthController).GetMethod(nameof(AuthController.Login))!
            .GetCustomAttributes<AllowAnonymousAttribute>().Should().NotBeEmpty("POST auth/login is anonymous");

        (await PostAsync("/login", Office, token: "person-a")).Should().Be(HttpStatusCode.OK);
        (await PostAsync("/login", Office, token: "person-b")).Should().Be(HttpStatusCode.TooManyRequests,
            "counted on the token's holder, every account an attacker opened would be a fresh guessing bucket");
        (await PostAsync("/login", Home, token: "person-a")).Should().Be(HttpStatusCode.OK, "another address is another bucket");
    }

    /// <summary>T-A3: two people behind one address, each on their own bucket.</summary>
    [Fact]
    public async Task StepUp_TwoPeopleFromOneAddress_CountApart()
    {
        (await PostAsync("/step-up", Office, token: "person-a")).Should().Be(HttpStatusCode.OK);
        (await PostAsync("/step-up", Office, token: "person-b")).Should().Be(HttpStatusCode.OK, "one person does not spend another's bucket");
        (await PostAsync("/step-up", Office, token: "person-a")).Should().Be(HttpStatusCode.TooManyRequests);
    }

    /// <summary>T-A3: one person from two addresses, on one bucket.</summary>
    [Fact]
    public async Task StepUp_OnePersonFromTwoAddresses_CountsOnce()
    {
        (await PostAsync("/step-up", Office, token: "person-a")).Should().Be(HttpStatusCode.OK);
        (await PostAsync("/step-up", Home, token: "person-a")).Should().Be(HttpStatusCode.TooManyRequests,
            "a new address is no new bucket for a signed-in person");
    }

    /// <summary>A token that fails, or none, counts on the address; it reaches no person's bucket.</summary>
    [Fact]
    public async Task StepUp_WithoutAVerifiedPerson_CountsOnTheAddress()
    {
        (await PostAsync("/step-up", Office, token: BearerSubject.Forged)).Should().Be(HttpStatusCode.OK);
        (await PostAsync("/step-up", Office)).Should().Be(HttpStatusCode.TooManyRequests, "both counted on the address");
        (await PostAsync("/step-up", Office, token: "person-a")).Should().Be(HttpStatusCode.OK, "the person's own bucket is untouched");
    }

    /// <summary>T-A5: an administrator's action that mails another person stays on the address.</summary>
    [Theory]
    [InlineData("/password-reset")]
    [InlineData("/two-factor-reset")]
    public async Task AnActionThatMailsAnotherAddress_CountsOnTheAddress_EvenForAPerson(string path)
    {
        (await PostAsync(path, Office, token: "admin-a")).Should().Be(HttpStatusCode.OK);
        (await PostAsync(path, Office, token: "admin-b")).Should().Be(HttpStatusCode.TooManyRequests,
            "counted per person, one owner of many accounts would multiply the mail");
        (await PostAsync(path, Home, token: "admin-a")).Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    /// An endpoint that authenticates with another scheme would refuse this principal: the
    /// default scheme's person is no identity there.
    /// </summary>
    [Fact]
    public async Task AnEndpointOfAnotherScheme_CountsOnTheAddress()
    {
        (await PostAsync("/machine-only", Office, token: "person-a")).Should().Be(HttpStatusCode.OK);
        (await PostAsync("/machine-only", Office, token: "person-b")).Should().Be(HttpStatusCode.TooManyRequests);
    }

    /// <summary>No authorization metadata at all: nobody is required, so the address counts.</summary>
    [Fact]
    public async Task AnEndpointWithoutAuthorization_CountsOnTheAddress()
    {
        (await PostAsync("/no-authorize", Office, token: "person-a")).Should().Be(HttpStatusCode.OK);
        (await PostAsync("/no-authorize", Office, token: "person-b")).Should().Be(HttpStatusCode.TooManyRequests);
    }

    /// <summary>
    /// Verifies a bearer value as the person it names, the way a valid access token names its
    /// <c>sub</c>; <see cref="Forged"/> fails, as a token with a bad signature does.
    /// </summary>
    private sealed class BearerSubject(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Forged = "forged";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ", StringComparison.Ordinal))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var subject = header["Bearer ".Length..];
            if (subject == Forged)
            {
                return Task.FromResult(AuthenticateResult.Fail("signature"));
            }

            var identity = new ClaimsIdentity([new Claim(RateLimitSubject.SubjectClaim, subject)], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
