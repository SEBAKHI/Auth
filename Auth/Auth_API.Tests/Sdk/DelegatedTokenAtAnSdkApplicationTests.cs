using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Infrastructure.Authentication;
using Auth.Sdk;
using Auth.Sdk.Authorization;
using Auth.Sdk.Extensions;
using Auth_API.Tests.Helpers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Auth_API.Tests.Sdk;

/// <summary>
/// OI-293 P4 (SDK 2.3): a token the token-exchange grant issued (token B: the person's own
/// permissions here, plus <c>act</c> naming the acting application) at an application protected by
/// the SDK. <see cref="DenyDelegatedAttribute"/> refuses it with 403 where the same person's own token
/// runs (K1), with inbound claim mapping on and off (K2), never lets an anonymous caller through
/// (K3), covers a whole controller and adds to <see cref="RequirePermissionAttribute"/> (K4), and needs
/// no registration beyond the platform's own (K8). <see cref="DelegationClaims"/> reads any
/// <c>act</c> as delegated and names the actor only from the shape the server writes (K5, K6).
/// </summary>
/// <remarks>
/// The harness of <see cref="MachineTokenAtAnSdkApplicationTests"/>: real tokens from
/// <see cref="JwtTokenService"/>, validated by <c>AddAuthSystemAuthentication</c> in a real pipeline,
/// with the signing key supplied locally. Each test starts its own host, so the mapping switch is
/// set before the scheme is built.
/// </remarks>
public sealed class DelegatedTokenAtAnSdkApplicationTests : IDisposable
{
    private const string Issuer = "https://auth.example.com";
    private const string Audience = "CRM";
    private const string Actor = "MCP";
    private const string DeletePermission = "crm:orders:delete";

    private readonly JwtTokenService _issuer = TestSigningKeys.Service(
        new JwtSettings { Issuer = Issuer, Audience = "auth-platform", KeyId = "test-key", PrivateKeyPem = TestSigningKeys.NewPrivateKeyPem() });

    private readonly User _person = TestHelpers.CreateUser(email: "person@example.com");
    private readonly Guid _sessionId = Guid.NewGuid();

    public void Dispose() => _issuer.Dispose();

    // ---- Tokens ----

    /// <summary>The person's own token for this application, as their sign-in here issues it.</summary>
    private string OwnToken(params string[] permissions) =>
        _issuer.GenerateAccessToken(
            _person,
            permissions,
            roles: [],
            authentication: AccessTokenAuthentication.Unrecorded,
            sessionId: _sessionId,
            organizationPermissions: null,
            audience: Audience,
            scope: "openid");

    /// <summary>Token B: what the token-exchange grant issues to the actor for this person and this application.</summary>
    private string DelegatedToken(params string[] permissions) =>
        _issuer.GenerateDelegatedAccessToken(
            _person,
            new TokenClaims([], permissions, []),
            _sessionId,
            Audience,
            "openid",
            Actor,
            DateTime.UtcNow.AddMinutes(5),
            // OI-309: the rate limit rides along; the target application reads nothing new.
            requestsPerMinutePerPerson: 60);

    /// <summary>
    /// A token signed with the issuer's key whose <c>act</c> has a shape the server never writes,
    /// or no <c>act</c> at all (<paramref name="act"/> null).
    /// </summary>
    private string HandMadeToken(object? act)
    {
        var claims = new Dictionary<string, object> { ["sub"] = _person.Id.ToString() };
        if (act is not null)
        {
            claims["act"] = act;
        }

        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            TokenType = "at+jwt",
            Issuer = Issuer,
            Audience = Audience,
            IssuedAt = now,
            Expires = now.AddMinutes(5),
            Claims = claims,
            SigningCredentials = _issuer.SigningKeys.Current
        });
    }

    private static object ActOfShape(string shape) => shape switch
    {
        "a string" => Actor,
        "an array" => new[] { Actor },
        "an object without sub" => new Dictionary<string, object> { ["iss"] = Issuer },
        "an object with a numeric sub" => new Dictionary<string, object> { ["sub"] = 5 },
        _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, null)
    };

    // ---- K1, K2: token B refused where the person's own token runs ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADelegatedToken_IsRefusedAtAMarkedEndpoint_WhereThePersonsOwnTokenRuns(bool mapInboundClaims)
    {
        await using var application = await StartApplicationAsync(mapInboundClaims);

        (await application.StatusAsync("/mvc/denied", OwnToken())).Should().Be(HttpStatusCode.OK);

        // The control: token B is a valid caller of this application (a plain [Authorize] endpoint
        // runs for it), so the 403 below is the attribute's and nothing else's.
        (await application.StatusAsync("/mvc/signed-in", DelegatedToken())).Should().Be(HttpStatusCode.OK);
        (await application.StatusAsync("/mvc/denied", DelegatedToken())).Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheActClaim_ReachesTheCallerUnderItsOwnName_WithClaimMappingOnAndOff(bool mapInboundClaims)
    {
        await using var application = await StartApplicationAsync(mapInboundClaims);

        var caller = await application.WhoAmIAsync(DelegatedToken());

        // The switch took effect in the pipeline: mapping renames sub, and only mapping does.
        caller.SubUnderItsOwnName.Should().Be(!mapInboundClaims);
        caller.ActUnderItsOwnName.Should().BeTrue();
        caller.Delegated.Should().BeTrue();
        caller.Actor.Should().Be(Actor);
    }

    // ---- K3: never an anonymous pass ----

    [Theory]
    [InlineData("/mvc/denied")]
    [InlineData("/mvc/wholly-denied/read")]
    [InlineData("/minimal/denied")]
    [InlineData("/minimal/required")]
    [InlineData("/minimal/group/item")]
    public async Task AMarkedEndpoint_ChallengesACallerWithoutAToken(string path)
    {
        await using var application = await StartApplicationAsync(mapInboundClaims: false);

        (await application.StatusAsync(path, token: null)).Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---- K4: a whole controller, and together with [RequirePermission] ----

    [Fact]
    public async Task OnAControllerClass_TheAttributeCoversEveryAction_AndAPermissionStillApplies()
    {
        await using var application = await StartApplicationAsync(mapInboundClaims: false);

        (await application.StatusAsync("/mvc/wholly-denied/read", OwnToken())).Should().Be(HttpStatusCode.OK);
        (await application.StatusAsync("/mvc/wholly-denied/read", DelegatedToken())).Should().Be(HttpStatusCode.Forbidden);

        // Token B holding the permission is refused all the same; the person's own token runs with
        // it and is refused without it, so both requirements apply.
        (await application.StatusAsync("/mvc/wholly-denied/order", DelegatedToken(DeletePermission), HttpMethod.Delete))
            .Should().Be(HttpStatusCode.Forbidden);
        (await application.StatusAsync("/mvc/wholly-denied/order", OwnToken(DeletePermission), HttpMethod.Delete))
            .Should().Be(HttpStatusCode.OK);
        (await application.StatusAsync("/mvc/wholly-denied/order", OwnToken(), HttpMethod.Delete))
            .Should().Be(HttpStatusCode.Forbidden);
    }

    // ---- K5: any act is delegated; the actor only from the server's shape ----

    [Theory]
    [InlineData("a string", true)]
    [InlineData("a string", false)]
    [InlineData("an array", true)]
    [InlineData("an array", false)]
    [InlineData("an object without sub", true)]
    [InlineData("an object without sub", false)]
    [InlineData("an object with a numeric sub", true)]
    [InlineData("an object with a numeric sub", false)]
    public async Task AnActOfAnotherShape_IsDelegated_NamesNoActor_AndIsRefused(string shape, bool mapInboundClaims)
    {
        await using var application = await StartApplicationAsync(mapInboundClaims);
        var token = HandMadeToken(ActOfShape(shape));

        // WhoAmIAsync asserts the 200 of a plain [Authorize] endpoint: the token is a valid caller.
        var caller = await application.WhoAmIAsync(token);

        caller.Delegated.Should().BeTrue();
        caller.Actor.Should().BeNull();
        (await application.StatusAsync("/mvc/denied", token)).Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AHandMadeTokenWithoutAct_RunsAtTheMarkedEndpoint()
    {
        // The control for the theory above: the issuer's key and claims alone are accepted, so the
        // refusals there are the act's.
        await using var application = await StartApplicationAsync(mapInboundClaims: false);
        var token = HandMadeToken(act: null);

        (await application.WhoAmIAsync(token)).Delegated.Should().BeFalse();
        (await application.StatusAsync("/mvc/denied", token)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public void AnActOnAnyIdentity_OrUnderAnotherLetterCase_MakesTheCallerDelegated()
    {
        var secondIdentity = new ClaimsPrincipal(new[]
        {
            new ClaimsIdentity([new Claim("sub", "person")], "Bearer"),
            new ClaimsIdentity([new Claim("act", """{"sub":"MCP"}""", "JSON")], "Other")
        });
        secondIdentity.IsDelegated().Should().BeTrue();
        secondIdentity.GetActor().Should().Be(Actor);

        var otherCase = new ClaimsPrincipal(new ClaimsIdentity([new Claim("ACT", "MCP")], "Bearer"));
        otherCase.IsDelegated().Should().BeTrue();
        otherCase.GetActor().Should().BeNull();
    }

    [Fact]
    public void AnActHoldingJsonTextAsAString_IsDelegated_ButNamesNoActor()
    {
        // The server's own rule: the actor is read from an object claim only, never from a string
        // that happens to hold JSON text.
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("act", """{"sub":"MCP"}""")], "Bearer"));

        principal.IsDelegated().Should().BeTrue();
        principal.GetActor().Should().BeNull();
    }

    [Fact]
    public void AnActWhoseSubNoStringCanHold_NamesNoActor_InsteadOfThrowing()
    {
        // An escaped lone surrogate parses as JSON, but GetString refuses it: GetActor answers
        // null, as for any other shape, rather than throwing into the caller (review F4).
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("act", """{"sub":"\ud800"}""", "JSON")], "Bearer"));

        principal.IsDelegated().Should().BeTrue();
        principal.GetActor().Should().BeNull();
    }

    [Fact]
    public void AnActMarkedJsonThatIsNotJson_NamesNoActor_InsteadOfThrowing()
    {
        // A host-built claim, never a validated token's: the parser refuses it with a JsonException,
        // and GetActor answers null (REVIEW 197 F3).
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("act", "{", "JSON")], "Bearer"));

        principal.IsDelegated().Should().BeTrue();
        principal.GetActor().Should().BeNull();
    }

    // ---- K6: no other caller is delegated ----

    [Fact]
    public async Task ThePersonsOwnToken_AMachineToken_AnApiKeyCaller_AndAnAnonymousOne_AreNotDelegated()
    {
        await using var application = await StartApplicationAsync(mapInboundClaims: false);
        var own = await application.WhoAmIAsync(OwnToken(DeletePermission));
        own.Delegated.Should().BeFalse();
        own.Actor.Should().BeNull();

        // A machine token carries the machine audience, which the application's bearer scheme
        // refuses (MachineTokenAtAnSdkApplicationTests), so it is read here with the same library.
        var machineToken = _issuer.GenerateMachineAccessToken(Audience, MachineClients.Scopes.All);
        var machine = await new JsonWebTokenHandler { MapInboundClaims = false }.ValidateTokenAsync(
            machineToken,
            new TokenValidationParameters
            {
                ValidIssuer = Issuer,
                ValidAudience = MachineClients.Audience,
                IssuerSigningKey = _issuer.SigningKeys.Current.Key
            });
        machine.IsValid.Should().BeTrue();
        new ClaimsPrincipal(machine.ClaimsIdentity).IsDelegated().Should().BeFalse();

        // The claims the ApiKey scheme builds (ApiKeyAuthenticationHandler).
        var keyId = Guid.NewGuid().ToString();
        var apiKey = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, keyId),
                new Claim("apikey_id", keyId),
                new Claim("application_id", Guid.NewGuid().ToString()),
                new Claim("apikey_name", "Import"),
                new Claim("environment", "Production"),
                new Claim("scope", DeletePermission),
                new Claim("permission", DeletePermission)
            ],
            AuthSystemConstants.ApiKeyScheme));
        apiKey.IsDelegated().Should().BeFalse();
        apiKey.GetActor().Should().BeNull();

        new ClaimsPrincipal(new ClaimsIdentity()).IsDelegated().Should().BeFalse();
    }

    // ---- V7: minimal APIs and route groups ----

    [Theory]
    [InlineData("/minimal/denied")]
    [InlineData("/minimal/required")]
    [InlineData("/minimal/group/item")]
    public async Task AMarkedMinimalEndpoint_RefusesADelegatedToken_AndRunsForThePersonsOwn(string path)
    {
        await using var application = await StartApplicationAsync(mapInboundClaims: false);

        (await application.StatusAsync(path, OwnToken())).Should().Be(HttpStatusCode.OK);
        (await application.StatusAsync(path, DelegatedToken())).Should().Be(HttpStatusCode.Forbidden);
    }

    // ---- K8: no registration beyond the platform's own ----

    [Theory]
    [InlineData("/mvc/denied")]
    [InlineData("/minimal/denied")]
    public async Task WithOnlyAddAuthorizationAndTheSdksPolicyProvider_TheAttributeStillRefusesADelegatedCaller(string path)
    {
        await using var application = await StartBareApplicationAsync();

        (await application.StatusAsync(path, HeaderScheme.Person)).Should().Be(HttpStatusCode.OK);
        (await application.StatusAsync(path, HeaderScheme.Delegated)).Should().Be(HttpStatusCode.Forbidden);
    }

    // ---- D3: the refusal names delegation as its reason ----

    [Fact]
    public async Task ARefusal_RecordsAFailureReasonFromTheRequirement()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        using var provider = services.BuildServiceProvider();
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var requirement = new DenyDelegatedRequirement();

        var delegated = new ClaimsPrincipal(new ClaimsIdentity([new Claim("act", """{"sub":"MCP"}""", "JSON")], "Bearer"));
        var refused = await authorization.AuthorizeAsync(delegated, resource: null, [requirement]);

        refused.Succeeded.Should().BeFalse();
        var reason = refused.Failure!.FailureReasons.Should().ContainSingle().Subject;
        reason.Handler.Should().BeSameAs(requirement);
        reason.Message.Should().Be(DenyDelegatedRequirement.FailureMessage);

        var person = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "person")], "Bearer"));
        (await authorization.AuthorizeAsync(person, resource: null, [requirement])).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task TwoMarks_RecordOneRefusalEach()
    {
        // A controller and its action both marked put two requirements in one policy. The framework
        // runs each, and each run visits both: every requirement answers for itself only, so a
        // delegated call records one reason per mark, not one per pair (REVIEW 197 F2).
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        using var provider = services.BuildServiceProvider();
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var onTheController = new DenyDelegatedRequirement();
        var onTheAction = new DenyDelegatedRequirement();

        var delegated = new ClaimsPrincipal(new ClaimsIdentity([new Claim("act", """{"sub":"MCP"}""", "JSON")], "Bearer"));
        var refused = await authorization.AuthorizeAsync(delegated, resource: null, [onTheController, onTheAction]);

        refused.Succeeded.Should().BeFalse();
        refused.Failure!.FailureReasons.Select(reason => reason.Handler).Should()
            .HaveCount(2).And.Contain(onTheController).And.Contain(onTheAction);

        var person = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "person")], "Bearer"));
        (await authorization.AuthorizeAsync(person, resource: null, [onTheController, onTheAction])).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task ARefusal_LogsTheEndpointAndTheActorAtInformation_NeverTheToken()
    {
        var logs = new CapturedLogs();
        await using var application = await StartApplicationAsync(mapInboundClaims: false, logs);
        var token = DelegatedToken();

        (await application.StatusAsync("/mvc/denied", token)).Should().Be(HttpStatusCode.Forbidden);
        (await application.StatusAsync("/mvc/denied", OwnToken())).Should().Be(HttpStatusCode.OK);

        // One line, for the refusal only.
        var entry = logs.Entries.Should().ContainSingle().Subject;
        entry.Category.Should().Be(typeof(DenyDelegatedRequirement).FullName);
        entry.Level.Should().Be(LogLevel.Information);
        entry.Message.Should().Contain(Actor).And.Contain(nameof(DelegationProbeController.Denied));
        entry.Message.Should().NotContain(token);
    }

    // ---- Hosts ----

    /// <summary>
    /// An application wired as the integration guide says: the SDK, MVC and minimal APIs. With
    /// <paramref name="logs"/>, the requirement's own log lines are captured; every other line is off.
    /// </summary>
    private async Task<ProbeApplication> StartApplicationAsync(bool mapInboundClaims, CapturedLogs? logs = null)
    {
        var host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddLogging(b =>
                    {
                        b.SetMinimumLevel(LogLevel.None);
                        if (logs is not null)
                        {
                            b.AddProvider(logs);
                            b.AddFilter(typeof(DenyDelegatedRequirement).FullName, LogLevel.Information);
                        }
                    });
                    services.AddRouting();
                    services.AddAuthorization();
                    services.AddAuthSystemAuthentication(options =>
                    {
                        options.BaseUrl = Issuer;
                        options.Issuer = Issuer;
                        options.Audience = Audience;
                    });
                    services.Configure<JwtBearerOptions>(AuthSystemConstants.BearerScheme, jwt =>
                    {
                        var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                        configuration.SigningKeys.Add(_issuer.SigningKeys.Current.Key);
                        jwt.Configuration = configuration;
                        jwt.MapInboundClaims = mapInboundClaims;
                    });
                    AddProbeControllers(services);
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(MapProbeEndpoints);
                }))
            .StartAsync();

        return new ProbeApplication(host, scheme: "Bearer");
    }

    /// <summary>
    /// As the platform API registers authorization (Program.cs): AddAuthorization and the SDK's
    /// policy provider, no AddAuthSystemAuthentication, and its own authentication scheme.
    /// </summary>
    private static async Task<ProbeApplication> StartBareApplicationAsync()
    {
        var host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddLogging(b => b.SetMinimumLevel(LogLevel.None));
                    services.AddRouting();
                    services.AddAuthentication(HeaderScheme.Name)
                        .AddScheme<AuthenticationSchemeOptions, HeaderScheme>(HeaderScheme.Name, _ => { });
                    services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
                    services.AddAuthorization();
                    AddProbeControllers(services);
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(MapProbeEndpoints);
                }))
            .StartAsync();

        return new ProbeApplication(host, scheme: HeaderScheme.Name);
    }

    private static void AddProbeControllers(IServiceCollection services) =>
        services.AddControllers().ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.FeatureProviders.Add(new TheseControllersOnly());
        });

    private static void MapProbeEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllers();

        endpoints.MapGet("/whoami", (ClaimsPrincipal user) => Results.Json(new WhoAmI(
                user.IsDelegated(),
                user.GetActor(),
                user.Claims.Any(c => c.Type == "sub"),
                user.Claims.Any(c => c.Type == "act"))))
            .RequireAuthorization();

        endpoints.MapGet("/minimal/denied", [DenyDelegated] () => "ok");
        endpoints.MapGet("/minimal/required", () => "ok").RequireAuthorization(new DenyDelegatedAttribute());
        endpoints.MapGroup("/minimal/group").RequireAuthorization(new DenyDelegatedAttribute()).MapGet("/item", () => "ok");
    }

    public sealed record WhoAmI(bool Delegated, string? Actor, bool SubUnderItsOwnName, bool ActUnderItsOwnName);

    private sealed class ProbeApplication(IHost host, string scheme) : IAsyncDisposable
    {
        private readonly HttpClient _client = host.GetTestClient();

        public async Task<HttpStatusCode> StatusAsync(string path, string? token, HttpMethod? method = null)
        {
            using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue(scheme, token);
            }

            using var response = await _client.SendAsync(request);
            return response.StatusCode;
        }

        public async Task<WhoAmI> WhoAmIAsync(string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/whoami");
            request.Headers.Authorization = new AuthenticationHeaderValue(scheme, token);
            using var response = await _client.SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            return (await response.Content.ReadFromJsonAsync<WhoAmI>())!;
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await host.StopAsync();
            host.Dispose();
        }
    }

    /// <summary>
    /// A stand-in for the platform's own scheme: <c>Header person</c> authenticates the person,
    /// <c>Header delegated</c> the same person with an <c>act</c> as the server writes it.
    /// </summary>
    private sealed class HeaderScheme(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "Header";
        public const string Person = "person";
        public const string Delegated = "delegated";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var header)
                || header.Scheme != Name)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim> { new("sub", "person") };
            if (header.Parameter == Delegated)
            {
                claims.Add(new Claim(DelegationClaims.ActorClaimType, """{"sub":"MCP"}""", "JSON"));
            }

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Name)));
        }
    }

    /// <summary>Every line the host writes through the categories its filters let through.</summary>
    private sealed class CapturedLogs : ILoggerProvider
    {
        public ConcurrentQueue<(string Category, LogLevel Level, string Message)> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(CapturedLogs owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                owner.Entries.Enqueue((category, logLevel, formatter(state, exception)));
        }
    }

    private sealed class TheseControllersOnly : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            feature.Controllers.Clear();
            feature.Controllers.Add(typeof(DelegationProbeController).GetTypeInfo());
            feature.Controllers.Add(typeof(WhollyDeniedController).GetTypeInfo());
        }
    }

    [ApiController]
    [Route("mvc")]
    public sealed class DelegationProbeController : ControllerBase
    {
        [HttpGet("denied")]
        [DenyDelegated]
        public string Denied() => "ok";

        [HttpGet("signed-in")]
        [Authorize]
        public string SignedIn() => "ok";
    }

    [ApiController]
    [Route("mvc/wholly-denied")]
    [DenyDelegated]
    public sealed class WhollyDeniedController : ControllerBase
    {
        [HttpGet("read")]
        public string Read() => "ok";

        [HttpDelete("order")]
        [RequirePermission(DeletePermission)]
        public string DeleteOrder() => "ok";
    }
}
