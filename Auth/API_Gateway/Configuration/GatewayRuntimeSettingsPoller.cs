using System.Net.Http.Headers;
using System.Net.Http.Json;
// Explicit, not only implicit: Auth_API.Tests compiles this file too (OI-326 PR C), without the web SDK's usings.
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace API_Gateway.Configuration;

/// <summary>
/// Keeps <see cref="GatewayRuntimeSettingsProvider"/> in step with the Auth API,
/// so a value saved in the system-settings console reaches this process too.
/// <para>
/// Polls rather than receives a push: the API would otherwise have to know the
/// address of every gateway instance, which stops working the moment there is
/// more than one or an instance restarts. A poll costs one small request per
/// interval against a dependency this process already has.
/// </para>
/// <para>
/// Every failure keeps the last known good values. An unreachable API must
/// degrade to stale settings, never to no settings — the gateway is the edge,
/// and an edge that loses its CORS policy takes the whole product down.
/// </para>
/// </summary>
public sealed class GatewayRuntimeSettingsPoller : BackgroundService
{
    private readonly GatewayRuntimeSettingsProvider _provider;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<GatewayRuntimeSettingsPoller> _logger;
    private readonly Uri _endpoint;
    private readonly string? _gatewayToken;
    private readonly string _tokenHeaderName;
    private readonly TimeSpan _interval;

    private readonly TimeProvider _time;

    private bool _loggedFailure;
    private bool _platformTokensLogged;
    private DateTimeOffset? _platformTokensConfirmedAt;

    /// <summary>
    /// How long the API lets any relying party reuse its keys (<c>DiscoveryController.JwksCacheControl</c>,
    /// <c>max-age=300</c>). Held platform keys go at the first pull that does not confirm them once one
    /// poll interval and this long have passed since the last pull that did (OI-326 row 482): a key the API
    /// withdraws stops counting a person here too, within two poll intervals and this long. A guard holds
    /// it to the API's value.
    /// </summary>
    internal static readonly TimeSpan ApiKeyReuse = TimeSpan.FromMinutes(5);

    public GatewayRuntimeSettingsPoller(
        GatewayRuntimeSettingsProvider provider,
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        ILogger<GatewayRuntimeSettingsPoller> logger,
        TimeProvider time)
    {
        _provider = provider;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _time = time;

        var baseUrl = configuration["Services:AuthApi:BaseUrl"]?.TrimEnd('/')
            ?? "http://localhost:5100";
        _endpoint = new Uri($"{baseUrl}/api/v1/internal/gateway-settings");

        _gatewayToken = configuration["Gateway:Token"];
        _tokenHeaderName = configuration["Gateway:TokenHeaderName"] ?? "X-Gateway-Token";
        _interval = TimeSpan.FromSeconds(
            Math.Clamp(configuration.GetValue("Services:AuthApi:SettingsPollSeconds", 30), 5, 3600));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrEmpty(_gatewayToken))
        {
            // Without the shared token the endpoint cannot authenticate us, so
            // polling would only produce 401s. Stay on the file layer and say so
            // once, rather than logging a failure every interval forever.
            _logger.LogInformation(
                "Gateway token is not configured; system-settings values stay on this process's configuration file.");
            return;
        }

        // A tick before the first delay: the process should not serve a stale
        // CORS policy for a whole interval after every restart.
        while (!stoppingToken.IsCancellationRequested)
        {
            await PollOnceAsync(stoppingToken);

            try
            {
                await Task.Delay(_interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One pull: internal so a test can run one without the loop's interval.</summary>
    internal async Task PollOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(5);

            using var request = new HttpRequestMessage(HttpMethod.Get, _endpoint);
            request.Headers.TryAddWithoutValidation(_tokenHeaderName, _gatewayToken);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var response = await client.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var payload = await response.Content
                .ReadFromJsonAsync<GatewayRuntimeSettingsPayload>(cancellationToken);

            if (payload is null)
            {
                ForgetKeysPastTheirLifetime();
                return;
            }

            var current = _provider.Current;

            // Every field falls back to what this process already holds. Two
            // things arrive here as an absent field: an API deployed before
            // this gateway (rolling upgrade, so it does not know RateLimits
            // yet) and a truncated response. Neither is a reason to run the
            // edge on zeros — a PermitLimit of 0 rejects every request, which
            // is a worse outage than the stale value it replaced.
            var limitsUsable = IsUsable(payload.RateLimits);
            if (!limitsUsable)
            {
                // Said out loud, once per pull, because the fallback is silent
                // by design and the line below still reports the version as
                // applied. The ordinary cause is a gateway deployed ahead of
                // the API: the API does not send a pair this build expects.
                _logger.LogWarning(
                    "Fetched rate limits were rejected and the current values kept: {Reason}. Is the Auth API older than this gateway?",
                    DescribeUnusable(payload.RateLimits));
            }

            // How the API verifies a platform token (OI-326 PR C): an unusable section keeps what this
            // process holds; an absent one (an older API) or an empty key set leaves it none, and every
            // bucket then counts the network.
            var platformTokens = GatewayPlatformTokens.Apply(payload.PlatformTokens, current.PlatformTokens, out var platformRejection);
            if (platformRejection is not null)
            {
                _logger.LogWarning(
                    "Fetched platform token keys were rejected and the current ones kept while they last: {Reason}.", platformRejection);

                // A rejected section confirms nothing: the held keys age as after a failed pull.
                platformTokens = KeysWithinTheirLifetime(platformTokens);
            }
            else
            {
                _platformTokensConfirmedAt = _time.GetUtcNow();
                if (!_platformTokensLogged || !ReferenceEquals(platformTokens, current.PlatformTokens))
                {
                    // The first pull says it too: the seed holds no keys, and a gateway that starts against
                    // an older API, or one that accepts no key, would otherwise say nothing.
                    LogPlatformTokens(platformTokens, sectionSent: payload.PlatformTokens is not null);
                    _platformTokensLogged = true;
                }
            }

            var settings = new GatewayRuntimeSettings(
                Version: payload.Version,
                CorsAllowedOrigins: payload.CorsAllowedOrigins ?? current.CorsAllowedOrigins,
                CorsAllowCredentials: payload.CorsAllowCredentials,
                HealthChecksExposeErrorDetails: payload.HealthChecksExposeErrorDetails,
                RateLimits: limitsUsable ? payload.RateLimits! : current.RateLimits,
                PlatformTokens: platformTokens);

            if (settings.Version != current.Version)
            {
                _provider.Update(settings);
                _logger.LogInformation(
                    "Applied system settings version {Version} from the Auth API ({OriginCount} CORS origins, admin limit {AdminPermitLimit}/{AdminWindowSeconds}s).",
                    settings.Version,
                    settings.CorsAllowedOrigins.Count,
                    settings.RateLimits.AdminPermitLimit,
                    settings.RateLimits.AdminWindowSeconds);
            }
            else
            {
                _provider.Update(settings);
            }

            _loggedFailure = false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            // Once per outage, not once per interval: a long API outage would
            // otherwise bury every other line in the gateway's log.
            if (!_loggedFailure)
            {
                _loggedFailure = true;
                _logger.LogWarning(
                    ex,
                    "Could not read system settings from the Auth API; continuing on the last known values.");
            }

            ForgetKeysPastTheirLifetime();
        }
    }

    /// <summary>
    /// After a pull that brought no settings: the held keys go once they are past their lifetime, and
    /// everything else this process holds stays (OI-326 row 482).
    /// </summary>
    private void ForgetKeysPastTheirLifetime()
    {
        var current = _provider.Current;
        var kept = KeysWithinTheirLifetime(current.PlatformTokens);
        if (!ReferenceEquals(kept, current.PlatformTokens))
        {
            _provider.Update(current with { PlatformTokens = kept });
        }
    }

    /// <summary>
    /// The held keys while no pull has confirmed them for longer than one poll interval and
    /// <see cref="ApiKeyReuse"/>; past that, none, said once: the keys are then gone, so the next
    /// unconfirmed pull finds nothing to drop. Every bucket counts the client's network again, as before
    /// PR C, until a pull brings keys.
    /// </summary>
    private GatewayPlatformTokens? KeysWithinTheirLifetime(GatewayPlatformTokens? held)
    {
        if (held is null || _platformTokensConfirmedAt is not { } confirmedAt)
        {
            return held;
        }

        var unconfirmedFor = _time.GetUtcNow() - confirmedAt;
        if (unconfirmedFor <= _interval + ApiKeyReuse)
        {
            return held;
        }

        _logger.LogWarning(
            "No pull has confirmed the Auth API's platform keys for {UnconfirmedFor}, more than the poll interval and the five minutes the API lets its keys be reused; they are dropped, and every bucket counts the client's network until a pull brings keys again.",
            unconfirmedFor);
        return null;
    }

    /// <summary>
    /// Says which keys a verified person is now counted by, or that there are none, and why (OI-326 PR C):
    /// an API older than this gateway sends no section, an API that accepts no key sends an empty one.
    /// </summary>
    private void LogPlatformTokens(GatewayPlatformTokens? platformTokens, bool sectionSent)
    {
        if (platformTokens is null && !sectionSent)
        {
            _logger.LogInformation(
                "The Auth API sends no platform keys; is it older than this gateway? Every bucket counts the client's network.");
            return;
        }

        if (platformTokens is null)
        {
            _logger.LogInformation(
                "The Auth API accepts no platform key now; every bucket counts the client's network.");
            return;
        }

        _logger.LogInformation(
            "Applied {KeyCount} platform token keys from the Auth API ({KeyIds}); a verified person is counted on their own buckets.",
            platformTokens.Keys.Count,
            string.Join(", ", platformTokens.Keys.Select(key => key.KeyId)));
    }

    /// <summary>
    /// Whether a fetched limit set can be run on. A window or permit count of
    /// zero would silence the whole edge, so a partially-populated payload is
    /// treated as no payload. A queue length of zero is legitimate — it means
    /// reject on arrival rather than hold.
    /// </summary>
    /// <remarks>
    /// EVERY permit/window pair has to be listed here, including any added later.
    /// A pair the API does not yet send arrives as 0 through the record, and a
    /// pair missing from this check is a pair that reaches the limiter as 0 —
    /// which does not degrade the route, it closes it: PermitLimit 0 refuses
    /// every request to it while the log reports the settings applied cleanly.
    /// The registration pair is exactly that shape, because a gateway deployed
    /// ahead of the API is the ordinary state of a rolling upgrade.
    /// </remarks>
    /// <summary>The first field that fails <see cref="IsUsable"/>, for the log line.</summary>
    private static string DescribeUnusable(GatewayRateLimits? limits)
    {
        if (limits is null) return "no RateLimits in the payload";

        var offending = new (string Name, bool Ok)[]
        {
            ("GlobalPermitLimit", limits.GlobalPermitLimit > 0), ("GlobalWindowSeconds", limits.GlobalWindowSeconds > 0), ("GlobalQueueLimit", limits.GlobalQueueLimit >= 0),
            ("AuthPermitLimit", limits.AuthPermitLimit > 0), ("AuthWindowSeconds", limits.AuthWindowSeconds > 0),
            ("RegisterPermitLimit", limits.RegisterPermitLimit > 0), ("RegisterWindowSeconds", limits.RegisterWindowSeconds > 0),
            ("ApiPermitLimit", limits.ApiPermitLimit > 0), ("ApiWindowSeconds", limits.ApiWindowSeconds > 0),
            ("AdminPermitLimit", limits.AdminPermitLimit > 0), ("AdminWindowSeconds", limits.AdminWindowSeconds > 0),
            ("RegistrationFollowupPermitLimit", limits.RegistrationFollowupPermitLimit > 0), ("RegistrationFollowupWindowSeconds", limits.RegistrationFollowupWindowSeconds > 0),
            ("TokenPermitLimit", limits.TokenPermitLimit > 0), ("TokenWindowSeconds", limits.TokenWindowSeconds > 0),
            ("TokenAssertionPermitLimit", limits.TokenAssertionPermitLimit > 0), ("TokenAssertionWindowSeconds", limits.TokenAssertionWindowSeconds > 0),
            ("AppReadPermitLimit", limits.AppReadPermitLimit > 0), ("AppReadWindowSeconds", limits.AppReadWindowSeconds > 0),
            ("PasskeyLookupPermitLimit", limits.PasskeyLookupPermitLimit > 0), ("PasskeyLookupWindowSeconds", limits.PasskeyLookupWindowSeconds > 0),
        }.FirstOrDefault(field => !field.Ok).Name;

        return offending is null ? "unknown" : $"{offending} is missing or 0";
    }

    private static bool IsUsable(GatewayRateLimits? limits) =>
        limits is not null
        && limits.GlobalPermitLimit > 0 && limits.GlobalWindowSeconds > 0 && limits.GlobalQueueLimit >= 0
        && limits.AuthPermitLimit > 0 && limits.AuthWindowSeconds > 0
        && limits.RegisterPermitLimit > 0 && limits.RegisterWindowSeconds > 0
        && limits.ApiPermitLimit > 0 && limits.ApiWindowSeconds > 0
        && limits.AdminPermitLimit > 0 && limits.AdminWindowSeconds > 0
        && limits.RegistrationFollowupPermitLimit > 0 && limits.RegistrationFollowupWindowSeconds > 0
        && limits.TokenPermitLimit > 0 && limits.TokenWindowSeconds > 0
        && limits.TokenAssertionPermitLimit > 0 && limits.TokenAssertionWindowSeconds > 0
        && limits.AppReadPermitLimit > 0 && limits.AppReadWindowSeconds > 0
        && limits.PasskeyLookupPermitLimit > 0 && limits.PasskeyLookupWindowSeconds > 0;

    /// <summary>
    /// The wire shape, deliberately separate from <see cref="GatewayRuntimeSettings"/>:
    /// every field is optional here because the sender may be an older build,
    /// and the mapping above decides what an absent field falls back to. Reading
    /// straight into the runtime record would hand it nulls and zeros its type
    /// says are impossible.
    /// </summary>
    private sealed record GatewayRuntimeSettingsPayload(
        int Version,
        IReadOnlyList<string>? CorsAllowedOrigins,
        bool CorsAllowCredentials,
        bool HealthChecksExposeErrorDetails,
        GatewayRateLimits? RateLimits,
        GatewayPlatformTokensPayload? PlatformTokens);
}
