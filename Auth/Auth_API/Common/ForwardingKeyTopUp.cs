using Auth.Application.Configuration;
using Auth.Infrastructure.Security;
using Auth.Shared.Configuration;
using Auth.Shared.Http;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Auth_API.Common;

/// <summary>
/// Writes the API Gateway's forwarding key into an existing secrets file that has none (OI-332): the one
/// secret topped up whatever <see cref="SecretManagementSettings.AutoGenerateKeys"/> says.
/// </summary>
/// <remarks>
/// <para>
/// Deployments turn <c>AutoGenerateKeys</c> off after their first start, as the deployment guide says, so a
/// top-up that waited for it would leave every one of them refused by the required-secrets check, with no
/// way to write the key while the API is down. It is safe for this key alone: nothing stored derives from
/// it, so a new key orphans nothing, and the deletion registry is not asked (X03).
/// </para>
/// <para>
/// The key is written only while the file still has none, under the same locks as every write (OI-217), and
/// an existing key is never replaced here. A new file gets its key from the first-start generator instead,
/// and without a file nothing is written.
/// </para>
/// </remarks>
public static class ForwardingKeyTopUp
{
    /// <summary>What a start found.</summary>
    public enum Outcome
    {
        /// <summary>The configuration already holds a key; nothing was written.</summary>
        Present,

        /// <summary>There is no secrets file to write into; the first-start generator owns a new file.</summary>
        NoFile,

        /// <summary>This process wrote a new key.</summary>
        Written,

        /// <summary>Another process wrote one since this one loaded the file; this process took that key.</summary>
        WrittenByAnotherProcess
    }

    /// <summary>
    /// Tops the key up when <paramref name="configuration"/> holds none and the secrets file exists, then
    /// layers the file again, so this process runs with the key the file holds.
    /// </summary>
    public static Outcome Run(
        ConfigurationManager configuration,
        IDataProtectionProvider dataProtectionProvider,
        SecretManagementSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(configuration[ForwardedForProof.KeyConfigurationKey]))
        {
            return Outcome.Present;
        }

        if (!File.Exists(settings.SecretFilePath))
        {
            return Outcome.NoFile;
        }

        var secrets = new DpapiSecretService(
            dataProtectionProvider, Options.Create(settings), NullLogger<DpapiSecretService>.Instance);

        // A file that does not decrypt stops here with the decryption error.
        secrets.LoadSecretsAsync(CancellationToken.None).GetAwaiter().GetResult();

        var written = secrets
            .ProvisionForwardingKeyAsync(KeyMaterialGenerator.GenerateForwardingKey(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Auth.Infrastructure.Configuration.SecretConfigurationExtensions.AddDpapiSecrets(
            configuration, dataProtectionProvider, settings.SecretFilePath);

        return written ? Outcome.Written : Outcome.WrittenByAnotherProcess;
    }
}
