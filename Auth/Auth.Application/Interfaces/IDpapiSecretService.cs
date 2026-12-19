using Auth.Application.Configuration;
using ErrorOr;

namespace Auth.Application.Interfaces;

/// <summary>
/// Service for managing DPAPI-encrypted secrets.
/// Provides centralized secret storage, encryption, and retrieval.
/// </summary>
public interface IDpapiSecretService
{
    // ═══════════════════════════════════════════════════════════════
    // File Operations
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// Checks if the secret file exists at the configured path.
    /// </summary>
    bool SecretFileExists();

    /// <summary>
    /// Gets the configured path to the secret file.
    /// </summary>
    string GetSecretFilePath();

    /// <summary>
    /// Loads and decrypts the secret configuration from the DPAPI file.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decrypted secret configuration, or empty configuration if file doesn't exist.</returns>
    /// <exception cref="SecretDecryptionException">When decryption fails.</exception>
    Task<SecretConfiguration> LoadSecretsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Changes the secrets file in one step: loads it, applies <paramref name="change"/>,
    /// and saves the result, all under the locks every other change takes, in this process
    /// and across the API processes that share the file (OI-217), so two changes never
    /// interleave and a save never writes back a file older than the last change (KR1). An
    /// error from <paramref name="change"/> saves nothing.
    /// </summary>
    /// <remarks>
    /// Every read-modify-write of the file goes through here. A load and a save under
    /// two separate lock acquisitions let an SMTP save that loaded before a keyring
    /// promote write the old ring back after it. A change another process is making is
    /// waited for, up to 30 seconds; past that, an <see cref="IOException"/> names the lock
    /// file and nothing is written.
    /// </remarks>
    /// <param name="change">Edits the loaded file in place and returns its result, or the reason to save nothing.</param>
    /// <param name="overwriteBackup">
    /// Saves twice, so the backup the file keeps of its previous version holds the new
    /// version too: what the change removed (a retired key's material) leaves the backup
    /// as well (SP 800-57 §5.3.6).
    /// </param>
    /// <param name="cancellationToken">Cancellation token; it stops nothing once the save started.</param>
    /// <param name="onSaved">
    /// Runs with the change's result once the file is saved, while the lock is still held:
    /// for state that must follow the file in the order the saves happened (the process's
    /// HMAC keyring), which a caller updating it after the call returns could get wrong.
    /// </param>
    /// <remarks>
    /// The first write is the change. When <paramref name="overwriteBackup"/> asks for a
    /// second write and only that one fails, the change stands and is reported as done; the
    /// failure is logged at Error naming the backup copy to overwrite or delete by hand.
    /// </remarks>
    Task<ErrorOr<T>> UpdateAsync<T>(
        Func<SecretConfiguration, ErrorOr<T>> change,
        bool overwriteBackup,
        CancellationToken cancellationToken,
        Action<T>? onSaved = null);

    // ═══════════════════════════════════════════════════════════════
    // Individual Secret Operations
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// Gets a specific secret value by key.
    /// </summary>
    /// <param name="key">The secret key (e.g., "SmtpPassword", "GatewayToken", "Custom:mykey").</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The secret value or null if not found.</returns>
    Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken);

    /// <summary>
    /// Sets a specific secret value.
    /// </summary>
    /// <param name="key">The secret key.</param>
    /// <param name="value">The secret value.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task SetSecretAsync(string key, string value, CancellationToken cancellationToken);

    /// <summary>
    /// Removes a specific secret (custom secrets only).
    /// </summary>
    /// <param name="key">The secret key (must be in Custom dictionary).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the secret was removed, false if it didn't exist.</returns>
    Task<bool> RemoveSecretAsync(string key, CancellationToken cancellationToken);

    // ═══════════════════════════════════════════════════════════════
    // Key Generation Operations
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// Generates a secure random gateway token and stores it.
    /// WARNING: The API Gateway will need to be reconfigured with the new token.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The generated gateway token.</returns>
    Task<string> GenerateGatewayTokenAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the API Gateway's forwarding key (OI-332) with a new random one, in the secrets file. The
    /// value is never returned: the API and the gateway each read it at startup, so restart the API, then the
    /// gateway right after it.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task GenerateForwardingKeyAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Generates the API Gateway's edge secret (OI-332 PR 2) and stores it in the secrets file, in place of any before
    /// it. Returned once, for the rule of the proxy in front of the gateway; the gateway reads it at startup, and
    /// nothing reads it back from here.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The generated secret.</returns>
    Task<string> GenerateEdgeSecretAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Generates all missing cryptographic keys (RSA, HMAC, Gateway token).
    /// Only generates keys that are not already configured.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="beforeSave">
    /// Called with what is about to be generated, after the keys exist in memory and before the
    /// file is written. Throwing from it writes nothing (X03: the startup path checks the database
    /// here, so a refused regeneration leaves no secrets file behind).
    /// </param>
    /// <returns>Summary of keys generated and skipped.</returns>
    Task<KeyGenerationResult> GenerateMissingKeysAsync(
        CancellationToken cancellationToken,
        Action<KeyGenerationResult>? beforeSave = null);

    // ═══════════════════════════════════════════════════════════════
    // Key Import Operations (bring-your-own-keys)
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// Stores a caller-supplied gateway token for inter-service authentication, encrypting it into
    /// the secrets file.
    /// WARNING: the API Gateway must be reconfigured with the same token.
    /// </summary>
    /// <param name="token">The gateway token to store.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task ImportGatewayTokenAsync(string token, CancellationToken cancellationToken);

    // ═══════════════════════════════════════════════════════════════
    // Status Operations
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// Gets the status of all configured secrets.
    /// Does not return actual secret values.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Status of each secret (configured/not configured).</returns>
    Task<SecretStatusResult> GetStatusAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Result of key generation operation.
/// </summary>
public class KeyGenerationResult
{
    /// <summary>
    /// Whether a new RSA key pair was generated.
    /// </summary>
    public bool RsaKeyGenerated { get; set; }

    /// <summary>
    /// Whether a new HMAC key was generated.
    /// </summary>
    public bool HmacKeyGenerated { get; set; }

    /// <summary>
    /// Whether a new gateway token was generated.
    /// </summary>
    public bool GatewayTokenGenerated { get; set; }

    /// <summary>
    /// Whether a new account-deletion identifier key was generated. The key is permanent.
    /// </summary>
    public bool IdentifierKeyGenerated { get; set; }

    /// <summary>
    /// The public key PEM (only set if RSA key was generated).
    /// </summary>
    public string? PublicKeyPem { get; set; }

    /// <summary>
    /// List of keys that were generated.
    /// </summary>
    public List<string> GeneratedKeys { get; set; } = new();

    /// <summary>
    /// List of keys that were skipped (already exist).
    /// </summary>
    public List<string> SkippedKeys { get; set; } = new();
}

/// <summary>
/// Status of configured secrets.
/// </summary>
public class SecretStatusResult
{
    /// <summary>
    /// Whether the secret file exists.
    /// </summary>
    public bool SecretFileExists { get; set; }

    /// <summary>
    /// Path to the secret file.
    /// </summary>
    public string SecretFilePath { get; set; } = string.Empty;

    /// <summary>
    /// Timestamp of last modification.
    /// </summary>
    public DateTime? LastModified { get; set; }

    /// <summary>
    /// Machine name where secrets were created.
    /// </summary>
    public string? MachineName { get; set; }

    /// <summary>
    /// Schema version of the secret file.
    /// </summary>
    public int SchemaVersion { get; set; }

    /// <summary>
    /// Status of each individual secret.
    /// </summary>
    public Dictionary<string, SecretStatus> Secrets { get; set; } = new();

    /// <summary>
    /// Whether this process runs with its secrets in plain settings files: the storage mode in force, which
    /// Development without a certificate falls back to whatever the file configures. The operations refused
    /// there, such as the forwarding key's rotation, are offered disabled, with the reason (review of #234).
    /// </summary>
    public bool PlainTextInForce { get; set; }

    /// <summary>
    /// Which restart a rotated forwarding key still waits for, from this process's state (OI-332 PR 2, R2-17): the
    /// Secret keys page keeps a notice up while it is not <see cref="ForwardingKeyRestart.None"/>.
    /// </summary>
    public ForwardingKeyRestart ForwardingKeyRestart { get; set; }
}

/// <summary>
/// The restart a rotated forwarding key still waits for. Both programs read the key only when they start, the API
/// first and the API Gateway right after it.
/// </summary>
public enum ForwardingKeyRestart
{
    /// <summary>Nothing waits, as far as this process sees: with no gateway request in ten minutes, it cannot see the gateway.</summary>
    None,

    /// <summary>The key in the secrets file is not the key this API runs with: restart the API.</summary>
    Api,

    /// <summary>In the last ten minutes, a gateway proof did not verify: restart the API Gateway.</summary>
    Gateway
}

/// <summary>
/// Status of an individual secret.
/// </summary>
public enum SecretStatus
{
    /// <summary>
    /// Secret is not configured.
    /// </summary>
    NotConfigured,

    /// <summary>
    /// Secret is configured with a value.
    /// </summary>
    Configured,

    /// <summary>
    /// Secret is configured but empty.
    /// </summary>
    Empty
}

/// <summary>
/// Exception thrown when secret decryption fails.
/// </summary>
public class SecretDecryptionException : Exception
{
    public SecretDecryptionException(string message) : base(message) { }
    public SecretDecryptionException(string message, Exception innerException) : base(message, innerException) { }
}
