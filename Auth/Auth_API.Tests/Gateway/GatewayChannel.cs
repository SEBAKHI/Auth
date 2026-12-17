using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using API_Gateway.Configuration;
using API_Gateway.RateLimiting;
using Auth.Application.Configuration;
using Auth.Application.SystemSettings;
using Auth.Infrastructure.Authentication;
using Auth_API.Common.Authentication;
using Auth_API.Modules.Internal.Controllers;
using Auth_API.Tests.Helpers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// The settings pull end to end, for OI-326 PR C. The API's real controller answers from its real
/// platform scheme (as <see cref="BearerSchemeRegistration"/> builds it) and its key set; the answer goes
/// over the wire as JSON; the gateway's real poller applies it; and the gateway's real middleware then
/// judges the requests a test sends.
/// </summary>
internal sealed class GatewayChannel
{
    public const string GatewayToken = "gateway-token";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private const int PollSeconds = 30;

    private Func<HttpResponseMessage> _answer = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

    public GatewayChannel()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gateway:Token"] = GatewayToken,
            ["Services:AuthApi:BaseUrl"] = "http://auth-api.test",
            ["Services:AuthApi:SettingsPollSeconds"] = PollSeconds.ToString(CultureInfo.InvariantCulture),
        }).Build();
        Settings = new GatewayRuntimeSettingsProvider(configuration);

        var clients = new Mock<IHttpClientFactory>();
        clients.Setup(factory => factory.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(new Answer(() => _answer())));
        Poller = new GatewayRuntimeSettingsPoller(Settings, clients.Object, configuration, Logs, Clock);
    }

    /// <summary>The interval the gateway's poller is configured with here.</summary>
    public static TimeSpan PollInterval { get; } = TimeSpan.FromSeconds(PollSeconds);

    /// <summary>The clock the poller ages the API's keys by; it reads the system time until a test moves it.</summary>
    public AdjustableTimeProvider Clock { get; } = new();

    /// <summary>What the gateway's poller logged.</summary>
    public CapturingLogger<GatewayRuntimeSettingsPoller> Logs { get; } = new();

    /// <summary>What the gateway holds.</summary>
    public GatewayRuntimeSettingsProvider Settings { get; }

    public GatewayRuntimeSettingsPoller Poller { get; }

    /// <summary>
    /// The API's answer to the pull: its controller, with the platform scheme built from
    /// <paramref name="startup"/> at start, the key set <paramref name="keys"/>, and the live configuration
    /// <paramref name="live"/>.
    /// </summary>
    public static GatewayRuntimeSettingsResponse ApiResponse(JwtSettings startup, ISigningKeyMaterial keys, IConfiguration? live = null)
    {
        var configuration = live ?? new ConfigurationBuilder().Build();
        using var provider = ApiServices(startup, keys, configuration);

        var controller = new GatewayRuntimeSettingsController(
            configuration,
            TestHelpers.CreateOptions(new GatewaySettings { ExpectedToken = GatewayToken }),
            Mock.Of<ISystemSettingsReloader>(reloader => reloader.Version == 7),
            provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>(),
            keys)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.HttpContext.Request.Headers["X-Gateway-Token"] = GatewayToken;

        return (GatewayRuntimeSettingsResponse)((OkObjectResult)controller.Get()).Value!;
    }

    /// <summary>The API's platform scheme as its registration builds it from <paramref name="startup"/>: its options, handler included.</summary>
    public static JwtBearerOptions ApiPlatformScheme(JwtSettings startup, ISigningKeyMaterial keys)
    {
        using var provider = ApiServices(startup, keys, new ConfigurationBuilder().Build());
        return provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(JwtBearerDefaults.AuthenticationScheme);
    }

    /// <summary>The API's answer as it goes over the wire.</summary>
    public static string ApiAnswer(JwtSettings startup, ISigningKeyMaterial keys, IConfiguration? live = null) =>
        JsonSerializer.Serialize(ApiResponse(startup, keys, live), Web);

    /// <summary>One pull the API answers with <paramref name="json"/>.</summary>
    public Task PullAsync(string json)
    {
        _answer = () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        return Poller.PollOnceAsync(CancellationToken.None);
    }

    /// <summary>One pull that fails: the API answers 503.</summary>
    public Task FailedPullAsync()
    {
        _answer = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        return Poller.PollOnceAsync(CancellationToken.None);
    }

    /// <summary>
    /// What the gateway's middleware marks a request with, for <paramref name="method"/>,
    /// <paramref name="path"/> and a bearer <paramref name="token"/>, if any.
    /// </summary>
    public async Task<GatewayCaller> CallerAsync(string method, string path, string? token, string? identity = null) =>
        GatewayCaller.Of(await MarkedAsync(method, path, token, identity));

    /// <summary>
    /// The request, for <paramref name="method"/> and <paramref name="path"/>, with a bearer
    /// <paramref name="token"/> and a rate-limit identity cookie <paramref name="identity"/> (OI-326 PR D)
    /// when given, as the gateway's middleware left it for the limiter.
    /// </summary>
    public async Task<HttpContext> MarkedAsync(string method, string path, string? token = null, string? identity = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        if (token is not null)
        {
            context.Request.Headers.Authorization = $"Bearer {token}";
        }

        if (identity is not null)
        {
            context.Request.Headers.Cookie = $"auth_idp=a-sign-on-token; {Auth.Shared.RateLimiting.RateLimitIdentity.CookieName}={identity}";
        }

        return await MarkAsync(context);
    }

    /// <summary><paramref name="context"/>, as built so far, after the gateway's middleware marked it for the limiter.</summary>
    public async Task<HttpContext> MarkAsync(HttpContext context)
    {
        var reached = 0;
        await new GatewayCallerMiddleware(_ =>
        {
            reached++;
            return Task.CompletedTask;
        }, Settings).InvokeAsync(context);

        reached.Should().Be(1, "the middleware passes every request on");
        return context;
    }

    /// <summary>
    /// The API's verifier of the rate-limit identity (OI-326 PR D), as its registration builds it from
    /// <paramref name="startup"/> and <paramref name="keys"/>, the schemes' own arguments.
    /// </summary>
    public static Auth_API.Common.RateLimiting.RateLimitIdentityVerifier ApiIdentityVerifier(JwtSettings startup, ISigningKeyMaterial keys)
    {
        using var provider = ApiServices(startup, keys, new ConfigurationBuilder().Build());
        return provider.GetRequiredService<Auth_API.Common.RateLimiting.RateLimitIdentityVerifier>();
    }

    /// <summary>The services the API registers its bearer schemes on (<see cref="BearerSchemeRegistration"/>).</summary>
    private static ServiceProvider ApiServices(JwtSettings startup, ISigningKeyMaterial keys, IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddSingleton(configuration);
        services.AddLogging();
        services.AddAuthSystemBearerSchemes(startup, keys);
        return services.BuildServiceProvider();
    }

    private sealed class Answer(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.GetValues("X-Gateway-Token").Should().Equal(GatewayToken);
            return Task.FromResult(respond());
        }
    }
}

/// <summary>
/// The keys of several signers, in order, as the API's key set would hold them: each signer's own, with
/// its private half, as a ring holds a key.
/// </summary>
internal sealed class SignerKeys(params ISigningKeyMaterial[] signers) : ISigningKeyMaterial
{
    public SigningCredentials Current => signers[0].Current;

    public IReadOnlyList<SecurityKey> VerificationKeys(DateTimeOffset now) =>
        signers.SelectMany(signer => signer.VerificationKeys(now)).ToArray();

    public IReadOnlyList<RsaSecurityKey> PublishedKeys(DateTimeOffset now) =>
        signers.SelectMany(signer => signer.PublishedKeys(now)).ToArray();
}
