using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace Auth.Shared.Configuration;

/// <summary>
/// Extension methods for adding DPAPI secret configuration to the configuration builder.
/// </summary>
public static class SecretConfigurationExtensions
{
    /// <summary>
    /// Adds DPAPI secret configuration source to the configuration builder.
    /// Secrets from the DPAPI file will override values from appsettings.json.
    /// </summary>
    /// <param name="builder">The configuration builder.</param>
    /// <param name="dataProtectionProvider">The data protection provider for decrypting secrets.</param>
    /// <param name="secretFilePath">
    /// Optional path to the secret file. Null, empty or blank uses the default location, in every
    /// host (OI-334: the gateway passes the configured value as it is, and an empty one used to load
    /// no file at all, so the gateway started without the secrets the file holds for it).
    /// </param>
    /// <returns>The configuration builder for chaining.</returns>
    /// <remarks>
    /// The default secret file location is:
    /// %LOCALAPPDATA%\AuthSystem\Secrets\secrets.dpapi
    ///
    /// Secrets are mapped to configuration keys as follows:
    /// - JwtPrivateKeyPem -> Jwt:PrivateKeyPem
    /// - RefreshTokenHmacKey -> Jwt:RefreshTokenHmacKeyPlain
    /// - SmtpPassword -> Email:Password
    /// - GatewayToken -> Gateway:ExpectedToken (Auth API) AND Gateway:Token (API Gateway)
    /// - GatewayForwardingKey -> Gateway:ForwardingKey (both)
    /// - GatewayEdgeSecret -> Gateway:EdgeSecret (API Gateway)
    /// - ConnectionStrings.AuthDb -> ConnectionStrings:AuthDb
    /// - HmacKeys and the HmacCurrentKeyId family -> Keyring:Hmac:*
    /// </remarks>
    /// <param name="onlyKeys">
    /// When set, the only configuration keys taken from the file (for example
    /// <see cref="DpapiSecretFilters.Gateway"/>); null takes every mapped secret.
    /// </param>
    public static IConfigurationBuilder AddDpapiSecrets(
        this IConfigurationBuilder builder,
        IDataProtectionProvider dataProtectionProvider,
        string? secretFilePath = null,
        IReadOnlySet<string>? onlyKeys = null)
    {
        builder.Add(new DpapiSecretConfigurationSource(
            ResolveSecretFilePath(secretFilePath), dataProtectionProvider, onlyKeys));
        return builder;
    }

    /// <summary>
    /// The file a configured <c>SecretManagement:SecretFilePath</c> names: the value itself, or the
    /// default location when it is null, empty or blank.
    /// </summary>
    public static string ResolveSecretFilePath(string? secretFilePath) =>
        string.IsNullOrWhiteSpace(secretFilePath) ? GetDefaultSecretFilePath() : secretFilePath;

    /// <summary>
    /// Gets the default path for the DPAPI secret file.
    /// </summary>
    /// <returns>The default secret file path.</returns>
    public static string GetDefaultSecretFilePath()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AuthSystem",
            "Secrets",
            "secrets.dpapi");
    }
}
