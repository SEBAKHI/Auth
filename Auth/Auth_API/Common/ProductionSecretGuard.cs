using Auth.Shared.Configuration;
using Microsoft.Extensions.Configuration;

namespace Auth_API.Common;

/// <summary>
/// Startup guard that refuses to run in Production when the crown-jewel secrets
/// (the JWT signing private key and the refresh-token HMAC key) are present in
/// plaintext in the configuration files. In Production these must live only in
/// encrypted secret storage (SecretManagement:StorageMode = Certificate/Dpapi),
/// never as plaintext in appsettings — a plaintext copy on disk defeats
/// encryption at rest and lets anyone who reads the file forge any token.
///
/// MUST be called BEFORE the DPAPI secret provider is layered onto configuration:
/// that provider injects the DECRYPTED key as Jwt:PrivateKeyPem, which would
/// otherwise be indistinguishable from a plaintext file value.
/// </summary>
public static class ProductionSecretGuard
{
    private static readonly string[] PlaintextSecretKeys =
    [
        "Jwt:PrivateKeyPem",
        // A plaintext PEM file on disk (X03): it wins over the encrypted secrets file, so
        // in Production it would decide the signing key outside encrypted storage.
        "Jwt:PrivateKeyPath",
        "Jwt:RefreshTokenHmacKeyPlain",
        "AccountDeletion:IdentifierHmacKeyPlain",
        "ExternalAuth:Apple:PrivateKeyPem",
        // Whoever holds it can exchange codes for this deployment's Google client.
        "ExternalAuth:Google:ClientSecret",
        // S13: whoever holds it can ask Cloudflare to judge tokens as this deployment.
        "BotDefense:TurnstileSecret",
        // OI-334: the gateway token under both its names, the forwarding key (OI-332) and the edge
        // secret (OI-332 PR 2). The gateway refuses the same four (GatewaySecretGuard).
        .. GatewaySecretGuard.PlaintextRefusedKeys
    ];

    /// <summary>
    /// Sections whose every child is key material (S11, S12): a keyring's keys and
    /// their state. A section is read child by child, because <c>configuration[key]</c>
    /// of a section is null even when the section is full.
    /// </summary>
    private static readonly string[] PlaintextSecretSections =
    [
        "Keyring:Hmac",
        "Keyring:Rsa"
    ];

    public static void EnsureNoPlaintextSecrets(IConfiguration configuration, bool isProduction)
    {
        if (!isProduction)
        {
            return;
        }

        var found = PlaintextSecretKeys
            .Where(key => !string.IsNullOrWhiteSpace(configuration[key]))
            .Concat(PlaintextSecretSections.SelectMany(section => configuration
                .GetSection(section)
                .AsEnumerable()
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
                .Select(pair => pair.Key)))
            .ToList();

        if (found.Count == 0)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Refusing to start: plaintext secret(s) [{string.Join(", ", found)}] were found in the " +
            "Production configuration. The JWT signing key, the refresh-token HMAC key, the keyrings, the gateway token " +
            "and the gateway's forwarding key must never be stored in plaintext in appsettings or the environment. Use " +
            "SecretManagement:StorageMode = Certificate (or Dpapi) " +
            "so they live encrypted in the secrets file, and REMOVE these plaintext values (and Jwt:PublicKeyPem) " +
            "from appsettings.Production.json; Jwt:PrivateKeyPath points at a plaintext key file, so remove it too. " +
            "If they were ever committed or exposed, rotate the keys.");
    }
}
