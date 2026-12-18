using Auth.Application.Configuration;

namespace Auth_API.Common;

/// <summary>
/// Reads <c>Gateway:ForwardedForTrust</c> once, at startup (OI-332): unset is
/// <see cref="ForwardedForTrust.GatewayProof"/>, and a value that is not one of its names refuses the start with
/// the key's name, instead of an unexplained conversion failure. Every start under
/// <see cref="ForwardedForTrust.Legacy"/> says, in a Warning, that the address of a request without a gateway
/// proof is what the request states.
/// </summary>
/// <remarks>
/// Program.cs calls this inside the "forwarded-for trust" startup step, so a refusal is one Fatal line. The value
/// comes from files alone: the system-settings registry marks it read-only, so the database never loads it.
/// </remarks>
public static class ForwardedForTrustSetting
{
    /// <summary>The configuration key.</summary>
    public const string ConfigurationKey = $"{GatewaySettings.SectionName}:{nameof(GatewaySettings.ForwardedForTrust)}";

    /// <summary>The trust the configuration states, a name compared ignoring case; Legacy is warned about.</summary>
    /// <exception cref="InvalidOperationException">The value is set and is not one of the names.</exception>
    public static ForwardedForTrust Read(IConfiguration configuration, Serilog.ILogger log)
    {
        var value = configuration[ConfigurationKey]?.Trim();
        var trust = ForwardedForTrust.GatewayProof;
        if (!string.IsNullOrEmpty(value))
        {
            var name = Enum.GetNames<ForwardedForTrust>()
                .FirstOrDefault(candidate => string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase));
            if (name is null)
            {
                throw new InvalidOperationException(
                    $"Refusing to start: {ConfigurationKey} must be {nameof(ForwardedForTrust.GatewayProof)} (the default, " +
                    $"also when it is not set) or {nameof(ForwardedForTrust.Legacy)}, and its value is neither.");
            }

            trust = Enum.Parse<ForwardedForTrust>(name);
        }

        if (trust == ForwardedForTrust.Legacy)
        {
            log.Warning(
                "Gateway:ForwardedForTrust is Legacy: a request without a valid API Gateway proof is counted and recorded " +
                "on the first address its forwarded-for header states, which any caller can forge. Set it back to " +
                "GatewayProof; SUNSET(S15) removes Legacy.");
        }

        return trust;
    }
}
