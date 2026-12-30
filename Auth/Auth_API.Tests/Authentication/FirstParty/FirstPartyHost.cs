using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Asp.Versioning;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Interfaces;
using Auth.Shared.Diagnostics;
using Auth.Shared.Http.ErrorContract;
using Auth_API.Common;
using Auth_API.Common.Authentication;
using Auth_API.Common.Errors;
using Auth_API.Common.FirstParty;
using Auth_API.Common.Middleware;
using Auth_API.Common.RateLimiting;
using Auth_API.Modules.Authentication.Controllers;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using Auth_Localization.Extensions;
using MediatR;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.Authentication.FirstParty;

/// <summary>
/// The REAL <see cref="AuthController"/> and <see cref="TwoFactorController"/> — their
/// attributes, filters and credential reading — on a test server, with the
/// mediator mocked. What these tests assert is what a browser would receive:
/// status, <c>Set-Cookie</c> headers and body.
/// </summary>
public sealed class FirstPartyHost : IAsyncDisposable
{
    public const string ConsoleApp = "https://console.example.com";
    public const string AccountsApp = "https://accounts.example.com";
    public const string Apex = "https://example.com";
    public const string Sibling = "https://evil.example.com";

    /// <summary>Where the API serves uploaded images and fonts, as its settings ship.</summary>
    public const string UploadsPath = "/uploads/images";

    private readonly IHost _host;
    private readonly SteppingTimerClock _refusalMinute;

    private FirstPartyHost(
        IHost host,
        SteppingTimerClock refusalMinute,
        Mock<ISender> sender,
        Mock<IIdpSessionReader> idpSessions,
        Mock<ICredentialRevocationService> revocation,
        WarningCollector warnings)
    {
        _host = host;
        _refusalMinute = refusalMinute;
        Sender = sender;
        IdpSessions = idpSessions;
        Revocation = revocation;
        Warnings = warnings.Messages;
        Client = host.GetTestClient();
    }

    public Mock<ISender> Sender { get; }

    /// <summary>
    /// The IdP session reader the filter asks how long a refresh cookie lives
    /// (OI-154). Answers "no live session" unless a test says otherwise.
    /// </summary>
    public Mock<IIdpSessionReader> IdpSessions { get; }

    /// <summary>The revocation the filter ends a replaced IdP session with (OI-154).</summary>
    public Mock<ICredentialRevocationService> Revocation { get; }

    public HttpClient Client { get; }

    /// <summary>The host's services, for a test that reads what a request saw.</summary>
    public IServiceProvider Services => _host.Services;

    /// <summary>Every Warning-or-higher message the host logged, rendered.</summary>
    public IReadOnlyCollection<string> Warnings { get; }

    /// <summary>
    /// Ends the minute in which the host counts its refusals (<see cref="RefusalTally"/>), so it writes the counts:
    /// that minute never ends by itself here.
    /// </summary>
    public void EndTheRefusalMinute() => _refusalMinute.Advance(RefusalTally.Interval);

    /// <param name="cookieEnabled">
    /// The refresh-cookie switch; null leaves the settings class's shipped default.
    /// </param>
    /// <param name="corsOrigins">The CORS list; null lists the console, the accounts app and the apex.</param>
    /// <param name="configureIdp">Any other identity-provider setting a test needs.</param>
    /// <param name="configureRateLimiter">
    /// The named rate-limit policies a test registers; null leaves the limiter out of the
    /// pipeline, so every other test here runs unthrottled as before. When set, the
    /// limiter sits where Program.cs puts it: after authentication, before authorization.
    /// </param>
    /// <param name="signInAllowance">
    /// The bot check's settings under which the sign-in allowance (OI-326 B1) runs, wired as
    /// Program.cs wires it: its middleware before the limiter, its scoped context, its result
    /// filter, at the login policy's default numbers (20 a minute). The passkey lookup's allowance
    /// (OI-326 B2) comes with it, as Program.cs wires it too: its middleware right after, its
    /// scoped context, at the passkey-lookup policy's default numbers (20 a minute). Null leaves
    /// both out.
    /// </param>
    /// <param name="browserRequestBarrier">
    /// Puts the browser request barrier (OI-326 B3) where Program.cs puts it: CORS, by the API's own
    /// policy provider over <paramref name="corsOrigins"/>, then the barrier through the API's wiring,
    /// before authentication and before anything counts. Off leaves both out, as before.
    /// </param>
    /// <param name="tokenAssertionFailures">
    /// The token classification's allowance of assertions that do not verify (OI-178, OI-326): its
    /// middleware goes in where Program.cs puts it, immediately before the limiter, with an
    /// authenticator that reads no claimed key. Null leaves it out.
    /// </param>
    /// <param name="socket">
    /// The address of every request's connection (OI-332), as a real socket would give it. Null leaves the
    /// test server's own, which is none.
    /// </param>
    /// <param name="gateway">
    /// Puts the gateway-token check in front, as Program.cs does, under these settings (OI-332). Null leaves
    /// it out, as in a deployment without a gateway.
    /// </param>
    /// <param name="authorizationNumbers">
    /// R1's number (OI-326 PR E), with which the authorization endpoint's limits are registered as Program.cs
    /// registers them, with the code budget, the memory of full partitions, and the result filter that answers
    /// their refusals. Null leaves them out.
    /// </param>
    /// <param name="loginNumbers">
    /// The login policy's numbers, which size the code budget and the memory of full partitions as
    /// <c>LoginAllowance</c> does in Program.cs (owner, row 487); twenty a minute when not given.
    /// </param>
    /// <param name="codeClock">
    /// The clock the code budget's windows are aligned on; the system's when not given. A test that counts
    /// codes within one window stops it, so the window cannot end between its requests.
    /// </param>
    /// <param name="argon2idGate">
    /// The server's Argon2id gate (OI-329), registered as Program.cs registers it, with the request's capacity
    /// refusal and the result filter that answers it. It comes with the sign-in allowance, whose attempt the refusal
    /// tells: pass <paramref name="signInAllowance"/> too. Null leaves it out.
    /// </param>
    public static async Task<FirstPartyHost> StartAsync(
        string[] firstPartyOrigins,
        bool? cookieEnabled,
        string[]? corsOrigins = null,
        Action<IdentityProviderSettings>? configureIdp = null,
        Action<RateLimiterOptions>? configureRateLimiter = null,
        BotDefenseSettings? signInAllowance = null,
        bool browserRequestBarrier = false,
        TokenAssertionFailureBudget? tokenAssertionFailures = null,
        System.Net.IPAddress? socket = null,
        GatewaySettings? gateway = null,
        Func<FixedWindowBudget>? authorizationNumbers = null,
        Func<FixedWindowBudget>? loginNumbers = null,
        TimeProvider? codeClock = null,
        IArgon2idGate? argon2idGate = null)
    {
        if (argon2idGate is not null && signInAllowance is null)
        {
            throw new ArgumentException("The Argon2id gate's refusal tells the sign-in attempt: pass the sign-in allowance too.", nameof(argon2idGate));
        }

        var sender = new Mock<ISender>();
        var idpSessions = new Mock<IIdpSessionReader>();
        var revocation = new Mock<ICredentialRevocationService>();
        var warnings = new WarningCollector();
        var refusalMinute = new SteppingTimerClock(DateTimeOffset.UnixEpoch);
        var cors = corsOrigins ?? [ConsoleApp, AccountsApp, Apex];

        var host = await new HostBuilder()
            .ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
                cors.Select((origin, index) => new KeyValuePair<string, string?>($"Cors:AllowedOrigins:{index}", origin))))
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddTestClientAddressResolver();
                    if (gateway is not null)
                    {
                        services.Configure<GatewaySettings>(settings =>
                        {
                            settings.ValidationEnabled = gateway.ValidationEnabled;
                            settings.ExpectedToken = gateway.ExpectedToken;
                            settings.ExemptPaths = gateway.ExemptPaths;
                        });
                    }

                    services.AddRouting();
                    services.AddAuthLocalization();
                    services.AddSingleton(sender.Object);
                    services.AddSingleton(idpSessions.Object);
                    services.AddSingleton(revocation.Object);
                    services.AddHttpContextAccessor();
                    services.AddScoped<IBrowserSignInContext, RequestOriginBrowserSignInContext>();
                    services.AddLogging(logging => logging.AddProvider(warnings));
                    services.Configure<IdentityProviderSettings>(settings =>
                    {
                        settings.FirstPartySpaOrigins = firstPartyOrigins;
                        if (cookieEnabled is { } enabled)
                        {
                            settings.SpaRefreshCookieEnabled = enabled;
                        }

                        configureIdp?.Invoke(settings);
                    });
                    services.PostConfigure<IdentityProviderSettings>(SettingsArrayNormalizer.Apply);

                    // The registrations Program.cs makes.
                    // The signer the session filter mints the rate-limit identity with, and the verifier
                    // BearerSchemeRegistration builds from the same key and issuer (OI-326 PR D).
                    services.AddSingleton<IJwtTokenService>(Signer);
                    services.AddSingleton(TimeProvider.System);
                    services.AddSingleton(provider => new RefusalTally(
                        refusalMinute, provider.GetRequiredService<ILogger<RefusalTally>>()));
                    services.AddSingleton(new RateLimitIdentityVerifier(AccessTokenValidation.IdentityCookie(SignerSettings, Signer.SigningKeys)));
                    services.AddScoped<IFirstPartyOriginResolver>(provider =>
                        FirstPartyOriginResolver.From(provider.GetRequiredService<IOptionsSnapshot<IdentityProviderSettings>>()));
                    services.AddSingleton<IRefreshCredentialSource, BodyRefreshCredentialSource>();
                    services.AddSingleton<IRefreshCredentialSource, FirstPartyCookieCredentialSource>();
                    services.AddScoped<RefreshCredentialReader>();

                    services.AddAuthentication(TestUserHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestUserHandler>(TestUserHandler.SchemeName, null);
                    services.AddAuthorization();
                    if (configureRateLimiter is not null)
                    {
                        services.AddRateLimiter(configureRateLimiter);
                    }

                    if (browserRequestBarrier)
                    {
                        services.AddCors();
                        services.AddSingleton<ICorsPolicyProvider, DynamicCorsPolicyProvider>();
                    }

                    if (tokenAssertionFailures is not null)
                    {
                        services.AddSingleton(tokenAssertionFailures);
                        services.AddSingleton(new TokenAssertionSightings(TimeProvider.System));
                        services.AddSingleton(Mock.Of<IClientAuthenticator>());
                    }

                    if (signInAllowance is not null)
                    {
                        services.AddSingleton(_ => new SignInFailureBudget(() => 0, () => new FixedWindowBudget(20, 60)));
                        services.AddSingleton(_ => new SignInSuccessWindows(() => 0, () => new FixedWindowBudget(20, 60)));
                        services.AddSingleton(_ => new PasskeyLookupAllowance(() => 0, () => new FixedWindowBudget(20, 60)));
                        services.AddScoped<SignInAttemptContext>();
                        services.AddScoped<ISignInAllowance>(provider => provider.GetRequiredService<SignInAttemptContext>());
                        services.AddScoped<ISignInAllowanceBotCheck>(provider => provider.GetRequiredService<SignInAttemptContext>());
                        services.AddScoped<PasskeyLookupContext>();
                        services.AddScoped<IPasskeyLookupAllowance>(provider => provider.GetRequiredService<PasskeyLookupContext>());
                        services.Configure<BotDefenseSettings>(settings =>
                        {
                            settings.Mode = signInAllowance.Mode;
                            settings.SiteKey = signInAllowance.SiteKey;
                            settings.TurnstileSecret = signInAllowance.TurnstileSecret;
                        });
                    }

                    if (argon2idGate is not null)
                    {
                        services.AddSingleton(argon2idGate);
                        services.AddScoped<CapacityRefusal>();
                        services.AddScoped<ICapacityRefusal>(provider => provider.GetRequiredService<CapacityRefusal>());
                    }

                    if (authorizationNumbers is not null)
                    {
                        var login = loginNumbers ?? (() => new FixedWindowBudget(20, 60));
                        services.AddSingleton(_ => new AuthorizationCodeBudget(() => 0, login, codeClock ?? TimeProvider.System));
                        services.AddSingleton(_ => new FullPendingPartitions(login));
                        services.AddScoped(provider => new AuthorizationRequestLimits(
                            provider.GetRequiredService<IHttpContextAccessor>(),
                            provider.GetRequiredService<AuthorizationCodeBudget>(),
                            authorizationNumbers,
                            provider.GetRequiredService<FullPendingPartitions>()));
                        services.AddScoped<IAuthorizationRequestLimits>(provider => provider.GetRequiredService<AuthorizationRequestLimits>());
                    }

                    services.AddControllers(options =>
                        {
                            if (signInAllowance is not null || authorizationNumbers is not null || argon2idGate is not null)
                            {
                                options.Filters.Add<SignInAllowanceResultFilter>(SignInAllowanceResultFilter.FilterOrder);
                            }
                        })
                        .AddJsonOptions(options => options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase)
                        .AddApiErrorContract()
                        .ConfigureApplicationPartManager(parts =>
                        {
                            parts.ApplicationParts.Clear();
                            parts.FeatureProviders.Add(new AuthControllersOnly());
                        });
                    services.AddApiVersioning(options =>
                    {
                        options.DefaultApiVersion = new ApiVersion(1, 0);
                        options.AssumeDefaultVersionWhenUnspecified = true;
                        options.ApiVersionReader = new UrlSegmentApiVersionReader();
                        // As Program.cs reports them, where a test compares whole answers (OI-326 B1).
                        options.ReportApiVersions = signInAllowance is not null;
                    }).AddMvc();
                })
                .Configure(app =>
                {
                    if (socket is not null)
                    {
                        app.Use((context, next) =>
                        {
                            context.Connection.RemoteIpAddress = socket;
                            return next(context);
                        });
                    }

                    app.UseAuthLocalization();
                    app.UseErrorContract();
                    if (gateway is not null)
                    {
                        app.UseMiddleware<GatewayTokenValidationMiddleware>();
                    }

                    app.UseRouting();
                    if (browserRequestBarrier)
                    {
                        app.UseCors();
                        app.UseApiBrowserRequestBarrier(UploadsPath);
                    }

                    app.UseAuthentication();

                    // Where Program.cs puts it (OI-326 PR D): it reads the identity on the five marked
                    // endpoints only, and refuses nothing.
                    app.UseMiddleware<RateLimitIdentityMiddleware>();
                    if (signInAllowance is not null)
                    {
                        app.UseMiddleware<SignInAllowanceMiddleware>();
                        app.UseMiddleware<PasskeyLookupAllowanceMiddleware>();
                    }

                    if (tokenAssertionFailures is not null)
                    {
                        app.UseMiddleware<TokenClientClassificationMiddleware>();
                    }

                    if (configureRateLimiter is not null)
                    {
                        app.UseRateLimiter();
                    }

                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapControllers());
                }))
            .StartAsync();

        return new FirstPartyHost(host, refusalMinute, sender, idpSessions, revocation, warnings);
    }

    /// <summary>A POST as a browser page on <paramref name="origin"/> would send it.</summary>
    public Task<HttpResponseMessage> PostAsync(
        string path,
        string json = "{}",
        string? origin = null,
        IEnumerable<string>? cookies = null,
        bool signedIn = false,
        Guid? sessionId = null,
        Guid? asUser = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (cookies is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        }

        if (signedIn || asUser is not null)
        {
            request.Headers.TryAddWithoutValidation(TestUserHandler.UserHeader, (asUser ?? Guid.NewGuid()).ToString());
        }

        if (sessionId is { } session)
        {
            request.Headers.TryAddWithoutValidation(TestUserHandler.SessionHeader, session.ToString());
        }

        return Client.SendAsync(request);
    }

    /// <summary>
    /// The sign-in allowance of the request a mocked handler is answering now (OI-326 B1), as the
    /// real handler receives it.
    /// </summary>
    public ISignInAllowance SignInAllowanceOfTheRequest =>
        Services.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>().HttpContext!
            .RequestServices.GetRequiredService<ISignInAllowance>();

    /// <summary>The capacity refusal of the request a mocked handler is answering now (OI-329), as the gate's behavior receives it.</summary>
    public ICapacityRefusal CapacityRefusalOfTheRequest =>
        Services.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>().HttpContext!
            .RequestServices.GetRequiredService<ICapacityRefusal>();

    /// <summary>The bot-check side of the same request's allowance.</summary>
    public ISignInAllowanceBotCheck SignInBotCheckOfTheRequest =>
        Services.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>().HttpContext!
            .RequestServices.GetRequiredService<ISignInAllowanceBotCheck>();

    /// <summary>
    /// The passkey lookup allowance of the request a mocked handler is answering now (OI-326 B2),
    /// as the real lookup handler receives it.
    /// </summary>
    public IPasskeyLookupAllowance PasskeyLookupAllowanceOfTheRequest =>
        Services.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>().HttpContext!
            .RequestServices.GetRequiredService<IPasskeyLookupAllowance>();

    public static string RefreshCookieOf(string origin) => FirstPartyOriginResolver.CookieNameFor(origin);

    public static IReadOnlyList<string> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToList() : [];

    public static TokenResponse Tokens(
        string refreshToken = "real-refresh-token", int refreshExpiresIn = 604800, Guid? userId = null) => new()
    {
        AccessToken = "access-token",
        RefreshToken = refreshToken,
        ExpiresIn = 900,
        RefreshExpiresIn = refreshExpiresIn,
        UserId = userId
    };

    /// <param name="refreshToken">The refresh token the sign-in issues.</param>
    /// <param name="persistent">Whether the person ticked "Stay signed in" (OI-154).</param>
    public static LoginResponse SignIn(string refreshToken = "real-refresh-token", bool persistent = false) => new()
    {
        Token = Tokens(refreshToken),
        User = new UserInfo { Id = SignedInUser, Email = "a@example.com", FirstName = "A", LastName = "B" },
        IdpSessionToken = "idp-session-token",
        IdpSessionId = MintedIdpSession,
        RateLimitIdentity = MintedIdentity(persistent),
        IdpSessionIsPersistent = persistent
    };

    /// <summary>
    /// The rate-limit identity the builder gives with the session <see cref="SignIn"/> mints (OI-326 PR D):
    /// a browser session's ends with the browser; a persistent one's cookie lasts the seven days of the
    /// session, as the session's own cookie does.
    /// </summary>
    public static RateLimitIdentityGrant MintedIdentity(bool persistent)
    {
        var ends = persistent ? DateTime.UtcNow.AddDays(7) : MintedIdpSessionEnds;
        return new RateLimitIdentityGrant(Signer.GenerateRateLimitIdentity(SignedInUser, ends), persistent ? ends : null);
    }

    /// <summary>The user <see cref="SignIn"/> signs in.</summary>
    public static readonly Guid SignedInUser = Guid.NewGuid();

    /// <summary>
    /// The absolute end of the IdP session <see cref="SignIn"/> mints (UTC, whole seconds): ten hours on,
    /// a browser session's default lifetime.
    /// </summary>
    public static readonly DateTime MintedIdpSessionEnds =
        DateTime.UnixEpoch.AddSeconds(DateTimeOffset.UtcNow.AddHours(10).ToUnixTimeSeconds());

    /// <summary>The issuer and key the hosts' signer mints with and their verifier accepts.</summary>
    public static JwtSettings SignerSettings { get; } = new()
    {
        Issuer = "https://auth.example.com",
        Audience = "authsystem-api",
        KeyId = "first-party-host-key",
        PrivateKeyPem = Helpers.TestSigningKeys.NewPrivateKeyPem()
    };

    /// <summary>The real token signer every host here registers (one key for the run: RSA keys are slow to make).</summary>
    public static Auth.Infrastructure.Authentication.JwtTokenService Signer { get; } = Helpers.TestSigningKeys.Service(SignerSettings);

    /// <summary>The IdP session <see cref="SignIn"/> mints.</summary>
    public static readonly Guid MintedIdpSession = Guid.NewGuid();

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    public static async Task<string?> ProblemCodeAsync(HttpResponseMessage response) =>
        (await JsonAsync(response)).TryGetProperty("code", out var code) ? code.GetString() : null;

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
    }

    /// <summary>Keeps every Warning-or-higher log message, so a test can assert on a counter event.</summary>
    private sealed class WarningCollector : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Collector(Messages);

        public void Dispose()
        {
        }

        private sealed class Collector(System.Collections.Concurrent.ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel)) messages.Enqueue(formatter(state, exception));
            }
        }
    }

    private sealed class AuthControllersOnly : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            feature.Controllers.Clear();
            feature.Controllers.Add(typeof(AuthController).GetTypeInfo());
            feature.Controllers.Add(typeof(TwoFactorController).GetTypeInfo());
            // S20 PR B: the passkey sign-in and its recovery are sign-in exits too.
            feature.Controllers.Add(typeof(PasskeysController).GetTypeInfo());
            // OI-326 B1: the invitation preview is an anonymous surface of the sign-in allowance.
            feature.Controllers.Add(typeof(Auth_API.Modules.OrganizationManagement.Controllers.InvitationsController).GetTypeInfo());
            // OI-326 B3: what a browser reaches from other sites, behind the barrier.
            feature.Controllers.Add(typeof(Auth_API.Controllers.DiscoveryController).GetTypeInfo());
            feature.Controllers.Add(typeof(Auth_API.Modules.NotificationManagement.Controllers.PublicPolicyController).GetTypeInfo());
            // OI-288: the upload, which the process's own ceiling bounds; no test here reaches its action.
            feature.Controllers.Add(typeof(Auth_API.Modules.Media.Controllers.ImagesController).GetTypeInfo());
        }
    }

    /// <summary>
    /// Signs a request in as the user its header names, with a "sub" claim — and a
    /// "sid" claim when a session header is sent, as an access token carries one.
    /// </summary>
    private sealed class TestUserHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";
        public const string UserHeader = "X-Test-User";
        public const string SessionHeader = "X-Test-Session";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(UserHeader, out var user))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            List<Claim> claims = [new Claim("sub", user.ToString())];
            if (Request.Headers.TryGetValue(SessionHeader, out var session))
            {
                claims.Add(new Claim("sid", session.ToString()));
            }

            var identity = new ClaimsIdentity(claims, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
