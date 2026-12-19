namespace Auth.Application.Configuration;

/// <summary>
/// Configuration settings for gateway token validation.
/// </summary>
public class GatewaySettings
{
    public const string SectionName = "Gateway";

    /// <summary>
    /// Gets or sets the header name for the gateway token.
    /// </summary>
    public string TokenHeaderName { get; set; } = "X-Gateway-Token";

    /// <summary>
    /// Gets or sets the expected gateway token value.
    /// This should be a strong random value shared between the gateway and API.
    /// </summary>
    public string ExpectedToken { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether gateway token validation is enabled.
    /// </summary>
    public bool ValidationEnabled { get; set; } = true;

    /// <summary>
    /// The exempt paths used when configuration supplies none at all. Applied by
    /// <see cref="SettingsArrayNormalizer"/> AFTER binding — never as the property
    /// initializer, because the configuration binder APPENDS configured entries to
    /// whatever array the property already holds, which would make these three
    /// permanently unremovable from any layer (see SettingsArrayNormalizer).
    /// The system-settings registry shows this list as the default (OI-332 PR 2). The API's
    /// appsettings.json ships six, these three among them; making the six the one default would
    /// change the list a configuration without entries runs with, which waits for a decision.
    /// </summary>
    public static readonly string[] DefaultExemptPaths =
    [
        "/.well-known/",
        "/health",
        "/ready"
    ];

    private const string ApiPathPrefix = "/api/";

    /// <summary>
    /// Whether the exempt-path entry <paramref name="entry"/> exempts <paramref name="path"/> from the gateway
    /// check: the one rule the check applies, and the one the posture and the console save state theirs over
    /// (review of #234). Ignoring case, an entry that ends in <c>/</c> exempts every path that starts with it, and
    /// any other entry the path itself and every path under it. A blank entry exempts nothing: an empty one would
    /// prefix-match every path, and the database layer pads a shrunk list with empty tombstones.
    /// </summary>
    public static bool ExemptPathMatches(string entry, string path)
    {
        if (string.IsNullOrWhiteSpace(entry))
        {
            return false;
        }

        return entry.EndsWith('/')
            ? path.StartsWith(entry, StringComparison.OrdinalIgnoreCase)
            : path.Equals(entry, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(entry + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether an exempt-path entry exempts some path under <c>/api/</c> from the gateway check, by
    /// <see cref="ExemptPathMatches"/> (OI-332 PR 2, TS5): <c>/</c>, <c>/api</c>, <c>/api/</c> and <c>/API/v1</c>
    /// each do. Trimmed first, as the bound list is (<see cref="SettingsArrayNormalizer"/>). A console save refuses
    /// such an entry; the security posture names one in the effective list from any layer.
    /// </summary>
    public static bool ExemptsApiPaths(string entry)
    {
        var value = entry.Trim();

        // Some path under /api/ is exempt exactly when /api/ itself is, or when the entry names a path under
        // /api/, which it always exempts.
        return ExemptPathMatches(value, ApiPathPrefix)
            || (value.StartsWith(ApiPathPrefix, StringComparison.OrdinalIgnoreCase) && ExemptPathMatches(value, value));
    }

    /// <summary>
    /// Gets or sets paths that are exempt from gateway token validation.
    /// Starts empty on purpose; <see cref="DefaultExemptPaths"/> is substituted
    /// after binding only when configuration provides nothing.
    /// </summary>
    public string[] ExemptPaths { get; set; } = [];

    /// <summary>
    /// Which <c>X-Forwarded-For</c> the API believes (OI-332). Read once at startup, never from the
    /// database, so a change needs a restart. <see cref="ForwardedForTrust.GatewayProof"/> unless set.
    /// </summary>
    public ForwardedForTrust ForwardedForTrust { get; set; } = ForwardedForTrust.GatewayProof;
}

/// <summary>
/// Which <c>X-Forwarded-For</c> the API believes (OI-332).
/// </summary>
public enum ForwardedForTrust
{
    /// <summary>
    /// Only a value the API Gateway proved with the forwarding key; any other request is counted and
    /// recorded on the address of its own connection.
    /// </summary>
    GatewayProof = 0,

    /// <summary>
    /// The rollback: a request without a valid proof is counted and recorded on the first address its
    /// <c>X-Forwarded-For</c> states, which any caller can forge. Removed by SUNSET(S15).
    /// </summary>
    Legacy = 1
}
