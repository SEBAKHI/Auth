namespace Auth.Sdk;

/// <summary>
/// Configuration options for the AuthSystem SDK.
/// </summary>
public class AuthSystemOptions
{
    /// <summary>
    /// The base URL of the AuthSystem (e.g., "https://auth.example.com").
    /// </summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// The expected JWT issuer.
    /// </summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>
    /// The expected JWT audience.
    /// </summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>
    /// The gateway token for service-to-service authentication with the AuthSystem.
    /// </summary>
    public string GatewayToken { get; set; } = string.Empty;

    /// <summary>
    /// How long to cache validated API key results. Default: 60 seconds.
    /// </summary>
    public TimeSpan ApiKeyCacheDuration { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long to cache validated webhook key results. Default: 5 minutes.
    /// </summary>
    public TimeSpan WebhookKeyCacheDuration { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Attach the stored user token to every request of the named HTTP client
    /// <see cref="AuthSystemConstants.HttpClientName"/>, and refresh it near its expiry and when it is
    /// refused. Default: true. Set to false, neither happens: a request goes out as the application
    /// wrote it, with a token of its own if it attached one.
    /// </summary>
    public bool EnableAutoRefresh { get; set; } = true;

    /// <summary>
    /// Seconds before token expiry to trigger a proactive refresh.
    /// Default: 120 (2 minutes). Set to 0 to refresh at the expiry itself, and on a 401 response.
    /// </summary>
    public int RefreshBufferSeconds { get; set; } = 120;

    /// <summary>The shortest <see cref="JwksRefreshInterval"/> allowed: 5 minutes, the AuthSystem's own cache of its key set.</summary>
    public static readonly TimeSpan MinJwksRefreshInterval = TimeSpan.FromMinutes(5);

    /// <summary>The longest <see cref="JwksRefreshInterval"/> allowed: 1 hour.</summary>
    public static readonly TimeSpan MaxJwksRefreshInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// How often the Bearer scheme fetches the AuthSystem's signing keys (its JWKS) again, even
    /// when every token still verifies. Default and maximum: 1 hour; minimum: 5 minutes (SDK 2.1).
    /// </summary>
    /// <remarks>
    /// This bounds how long a key the AuthSystem withdrew in an emergency, because it leaked, still
    /// verifies forged tokens here: the library default is 12 hours. It holds while the AuthSystem
    /// can be reached: a refetch that fails leaves the key set already held in use, so a withdrawn
    /// key keeps verifying here until a refetch succeeds or the application restarts. A token signed
    /// with a key this application has not seen yet triggers a fetch on its own, at most every
    /// 5 minutes, so a scheduled rotation never waits for this interval.
    /// </remarks>
    public TimeSpan JwksRefreshInterval { get; set; } = MaxJwksRefreshInterval;

    /// <summary>
    /// This application's code, its <c>client_id</c> as a machine client. One of the three machine
    /// options; the machine client is active only when all three are set.
    /// </summary>
    public string? ClientId { get; set; }

    /// <summary>
    /// The <c>kid</c> of this application's machine key, as the console showed it when the key was
    /// created.
    /// </summary>
    public string? MachineKeyId { get; set; }

    /// <summary>
    /// The machine key's private key, PKCS#8 PEM (<c>-----BEGIN PRIVATE KEY-----</c>), P-256.
    /// A secret: load it from a secret store, never from a file under version control.
    /// </summary>
    public string? MachinePrivateKeyPem { get; set; }

    /// <summary>
    /// True when the three machine options are set, and so are <see cref="BaseUrl"/> (where the
    /// token request goes) and <see cref="Issuer"/> (the assertion's audience). Without the issuer
    /// the AuthSystem refuses every assertion, which would read as a wrong key rather than as the
    /// configuration error it is.
    /// </summary>
    public bool IsMachineClientConfigured =>
        !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(MachineKeyId)
        && !string.IsNullOrWhiteSpace(MachinePrivateKeyPem)
        && !string.IsNullOrWhiteSpace(BaseUrl)
        && !string.IsNullOrWhiteSpace(Issuer);
}
