using Auth.Shared.Http;
using Microsoft.Extensions.Configuration;

namespace Auth.Shared.Configuration;

/// <summary>
/// The API Gateway's secrets as configuration keys, refused as plaintext in Production by both hosts
/// (OI-334): the gateway token under its two names, and the forwarding key (OI-332).
/// </summary>
/// <remarks>
/// They live in the encrypted secrets file. A plaintext copy in an appsettings file or an environment
/// variable sits on disk unprotected, and it also wins over the file for the gateway, whose only other
/// source would be that file. An empty or blank value is no value: the shipped files carry empty ones on
/// purpose. Each host checks BEFORE it layers the secrets file, which supplies the same keys decrypted.
/// </remarks>
public static class GatewaySecretGuard
{
    /// <summary>
    /// <c>Gateway:Token</c> (the gateway's), <c>Gateway:ExpectedToken</c> (the API's), <c>Gateway:ForwardingKey</c>
    /// (both) and <c>Gateway:EdgeSecret</c> (the gateway's, R2-23).
    /// </summary>
    public static readonly IReadOnlyList<string> PlaintextRefusedKeys =
    [
        "Gateway:Token",
        "Gateway:ExpectedToken",
        ForwardedForProof.KeyConfigurationKey,
        EdgeProof.SecretConfigurationKey
    ];

    /// <summary>The keys of <see cref="PlaintextRefusedKeys"/> that hold a value.</summary>
    public static IReadOnlyList<string> FindPopulated(IConfiguration configuration) =>
        PlaintextRefusedKeys.Where(key => !string.IsNullOrWhiteSpace(configuration[key])).ToList();

    /// <summary>The gateway's check, run before the secrets file is layered.</summary>
    /// <exception cref="InvalidOperationException">A key holds a value in Production; the message names it.</exception>
    public static void EnsureNoneInPlaintext(IConfiguration configuration, bool isProduction)
    {
        if (!isProduction)
        {
            return;
        }

        var found = FindPopulated(configuration);
        if (found.Count == 0)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Refusing to start: plaintext gateway secret(s) [{string.Join(", ", found)}] were found in the Production " +
            "configuration. The gateway token and the forwarding key live in the encrypted secrets file the Auth API " +
            "writes: point SecretManagement:SecretFilePath, DataProtection:KeyPath and the certificate settings at the " +
            "Auth API's folder, and REMOVE these values from appsettings and the environment. If they were ever " +
            "committed or exposed, rotate them.");
    }
}
