// Explicit, not only implicit: Auth_API.Tests compiles this file too (OI-326 PR C), without the web SDK's usings.
using Microsoft.Extensions.Configuration;

namespace API_Gateway.Configuration;

/// <summary>
/// The settings this process shares with the Auth API, as last known.
/// </summary>
/// <param name="Version">
/// The API's settings-layer version at the time these values were fetched.
/// <c>int.MaxValue</c> means "never fetched" — the values are this process's own file
/// layer. Never a negative number: it stands in every counting key, a key reads the same in
/// every language, and a minus sign does not.
/// </param>
/// <param name="PlatformTokens">
/// How the API verifies a platform access token (OI-326 PR C); null while this process holds no key,
/// and then every bucket counts the network.
/// </param>
public sealed record GatewayRuntimeSettings(
    int Version,
    IReadOnlyList<string> CorsAllowedOrigins,
    bool CorsAllowCredentials,
    bool HealthChecksExposeErrorDetails,
    GatewayRateLimits RateLimits,
    GatewayPlatformTokens? PlatformTokens);

/// <summary>
/// The limiter numbers this process runs on.
/// <para>
/// Editable from the system-settings console even though the console cannot
/// see this process: the API serves them over the same pull that already
/// carries the CORS policy. A change lands within one poll interval, and
/// <c>Program.cs</c> stamps the settings version into every partition key so
/// the new limit applies to fresh partitions instead of waiting for open
/// windows to idle out.
/// </para>
/// </summary>
public sealed record GatewayRateLimits(
    int GlobalPermitLimit,
    int GlobalWindowSeconds,
    int GlobalQueueLimit,
    int AuthPermitLimit,
    int AuthWindowSeconds,
    int RegisterPermitLimit,
    int RegisterWindowSeconds,
    int ApiPermitLimit,
    int ApiWindowSeconds,
    int AdminPermitLimit,
    int AdminWindowSeconds,
    // The sign-up follow-up pair (code check + completion). Appended last: an
    // API deployed before this gateway does not send it, and the poller's
    // IsUsable check is what keeps the resulting 0 from ever reaching a limiter.
    int RegistrationFollowupPermitLimit,
    int RegistrationFollowupWindowSeconds,
    // The token budget (OI-171): token-route and revoke-route. Appended last
    // for the same reason as the pair above, and listed in IsUsable for the
    // same reason: an API older than this gateway sends no such pair.
    int TokenPermitLimit,
    int TokenWindowSeconds,
    // Token requests that carry a client assertion, per address (OI-178): their
    // own ceiling, outside the global limiter. Appended last and listed in
    // IsUsable for the same reason as the pairs above.
    int TokenAssertionPermitLimit,
    int TokenAssertionWindowSeconds,
    // The application directory's route, per address (OI-194). Appended last and listed in
    // IsUsable for the same reason as the pairs above.
    int AppReadPermitLimit,
    int AppReadWindowSeconds,
    // The passkey lookup's route (OI-280). Appended last and listed in IsUsable for the same
    // reason as the pairs above.
    int PasskeyLookupPermitLimit,
    int PasskeyLookupWindowSeconds);

/// <summary>
/// Holds the current <see cref="GatewayRuntimeSettings"/> for every consumer in
/// this process.
/// <para>
/// Seeded from this process's own configuration file so the gateway is fully
/// functional before the first poll and whenever the API is unreachable —
/// fail-open to the file layer, mirroring DbSettingsConfigurationProvider on the
/// API side. The database being unavailable must never take the edge down.
/// </para>
/// </summary>
public sealed class GatewayRuntimeSettingsProvider
{
    private volatile GatewayRuntimeSettings _current;

    public GatewayRuntimeSettingsProvider(IConfiguration configuration)
    {
        _current = new GatewayRuntimeSettings(
            Version: int.MaxValue,
            CorsAllowedOrigins: configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [],
            CorsAllowCredentials: configuration.GetValue("Cors:AllowCredentials", false),
            HealthChecksExposeErrorDetails: configuration.GetValue("HealthChecks:ExposeErrorDetails", false),
            // Seeded from THIS process's "RateLimiting" section — the API knows
            // the same values under "GatewayRateLimiting", named apart there
            // only so they cannot be confused with the API's own limits.
            RateLimits: ReadRateLimits(configuration),
            // No file layer: the keys come from the API alone, and until they do every bucket counts
            // the network (OI-326 PR C).
            PlatformTokens: null);
    }

    /// <summary>The values every consumer reads, at the moment it reads them.</summary>
    public GatewayRuntimeSettings Current => _current;

    /// <summary>Replaces the current values after a successful fetch.</summary>
    public void Update(GatewayRuntimeSettings settings) => _current = settings;

    private static GatewayRateLimits ReadRateLimits(IConfiguration configuration) => new(
        GlobalPermitLimit: configuration.GetValue("RateLimiting:GlobalPermitLimit", 1000),
        GlobalWindowSeconds: configuration.GetValue("RateLimiting:GlobalWindowSeconds", 60),
        GlobalQueueLimit: configuration.GetValue("RateLimiting:GlobalQueueLimit", 100),
        AuthPermitLimit: configuration.GetValue("RateLimiting:AuthPermitLimit", 20),
        AuthWindowSeconds: configuration.GetValue("RateLimiting:AuthWindowSeconds", 60),
        RegisterPermitLimit: configuration.GetValue("RateLimiting:RegisterPermitLimit", 200),
        RegisterWindowSeconds: configuration.GetValue("RateLimiting:RegisterWindowSeconds", 60),
        ApiPermitLimit: configuration.GetValue("RateLimiting:ApiPermitLimit", 100),
        ApiWindowSeconds: configuration.GetValue("RateLimiting:ApiWindowSeconds", 60),
        AdminPermitLimit: configuration.GetValue("RateLimiting:AdminPermitLimit", 120),
        AdminWindowSeconds: configuration.GetValue("RateLimiting:AdminWindowSeconds", 60),
        RegistrationFollowupPermitLimit: configuration.GetValue("RateLimiting:RegistrationFollowupPermitLimit", 400),
        RegistrationFollowupWindowSeconds: configuration.GetValue("RateLimiting:RegistrationFollowupWindowSeconds", 60),
        TokenPermitLimit: configuration.GetValue("RateLimiting:TokenPermitLimit", 300),
        TokenWindowSeconds: configuration.GetValue("RateLimiting:TokenWindowSeconds", 60),
        TokenAssertionPermitLimit: configuration.GetValue("RateLimiting:TokenAssertionPermitLimit", 6000),
        TokenAssertionWindowSeconds: configuration.GetValue("RateLimiting:TokenAssertionWindowSeconds", 60),
        AppReadPermitLimit: configuration.GetValue("RateLimiting:AppReadPermitLimit", 600),
        AppReadWindowSeconds: configuration.GetValue("RateLimiting:AppReadWindowSeconds", 60),
        PasskeyLookupPermitLimit: configuration.GetValue("RateLimiting:PasskeyLookupPermitLimit", 20),
        PasskeyLookupWindowSeconds: configuration.GetValue("RateLimiting:PasskeyLookupWindowSeconds", 60));
}
