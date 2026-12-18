using Auth.Application.Configuration;
using Auth.Infrastructure.Security;
using Auth.Shared.Configuration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

// SecretConfiguration exists in BOTH Auth.Application.Configuration and
// Auth.Shared.Configuration with identical members. DpapiSecretService binds the
// Application copy, so that is the one reflected over here.
using SecretFile = Auth.Application.Configuration.SecretConfiguration;

namespace Auth_API.Tests.SecretManagement;

/// <summary>
/// Both secret generators must provision every secret in
/// <see cref="RequiredSecretsRegistry"/>.
///
/// <para>
/// The bug these tests exist for: the account-deletion identifier HMAC key was
/// added to the PlainText generator and never to the encrypted-file generator.
/// Development generated it, Production could not, and the gap surfaced only as
/// a 500 on every signup under Certificate/Dpapi storage — the reservation guard sits on all four
/// account-creation paths — while the whole suite stayed green because nothing
/// ever exercised Certificate/Dpapi provisioning.
/// </para>
///
/// <para>
/// These run the real generators against a temporary secrets file rather than
/// pattern-matching their source, so a generator that lists a secret but fails
/// to persist it still fails here.
/// </para>
/// </summary>
public class RequiredSecretsCoverageTests : IDisposable
{
    private readonly string _workingDirectory = Path.Combine(
        Path.GetTempPath(), "authsystem-secret-tests", Guid.NewGuid().ToString("N"));

    public RequiredSecretsCoverageTests() => Directory.CreateDirectory(_workingDirectory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_workingDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leaked temp directory must never fail a test run.
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task EncryptedFileGenerator_ProvisionsEveryRequiredSecret()
    {
        var service = CreateEncryptedFileService(out _);

        await service.GenerateMissingKeysAsync(CancellationToken.None);
        var secrets = await service.LoadSecretsAsync(CancellationToken.None);

        var unprovisioned = RequiredSecretsRegistry.All
            .Where(secret => string.IsNullOrWhiteSpace(ReadProperty(secrets, secret.SecretFileProperty)))
            .Select(secret => $"{secret.SecretFileProperty} (for {secret.ConfigurationKey})")
            .ToList();

        unprovisioned.Should().BeEmpty(
            "GenerateMissingKeysAsync is the ONLY provisioning path in Certificate/Dpapi mode, which is the " +
            "mode production runs in — a required secret it does not generate simply never exists there");
    }

    [Fact]
    public async Task EncryptedFileGenerator_IsIdempotent_AndNeverRegeneratesAnExistingSecret()
    {
        var service = CreateEncryptedFileService(out _);

        await service.GenerateMissingKeysAsync(CancellationToken.None);
        var first = await service.LoadSecretsAsync(CancellationToken.None);
        var before = Snapshot(first);

        await service.GenerateMissingKeysAsync(CancellationToken.None);
        var second = await service.LoadSecretsAsync(CancellationToken.None);

        Snapshot(second).Should().BeEquivalentTo(before,
            "a second pass must skip every secret that already exists — regenerating the permanent " +
            "identifier key orphans the deletion registry, and regenerating the gateway token locks the " +
            "API Gateway out of the API");
    }

    [Fact]
    public void PlainTextGenerator_ProvisionsEveryRequiredSecret()
    {
        var result = PlainTextSecretInitializer.EnsureSecrets(
            new ConfigurationBuilder().Build(),
            _workingDirectory,
            autoGenerate: true,
            targetFile: "appsettings.Test.local.json");

        result.Generated.Should().BeTrue();

        var unprovisioned = RequiredSecretsRegistry.All
            .Where(secret => !result.ConfigValues.TryGetValue(secret.ConfigurationKey, out var value)
                             || string.IsNullOrWhiteSpace(value))
            .Select(secret => secret.ConfigurationKey)
            .ToList();

        unprovisioned.Should().BeEmpty(
            "the PlainText generator must cover the same set as the encrypted-file generator, otherwise " +
            "Development and Production disagree about which secrets exist");
    }

    [Fact]
    public void EveryRequiredSecret_IsMappedFromTheSecretFileIntoConfiguration()
    {
        // Generation is worthless if the value never reaches the configuration
        // key the process actually reads.
        var mapping = File.ReadAllText(Path.Combine(
            SolutionDirectory(), "Auth.Shared", "Configuration", "DpapiSecretConfigurationProvider.cs"));

        foreach (var secret in RequiredSecretsRegistry.All)
        {
            mapping.Should().Contain($"\"{secret.ConfigurationKey}\"",
                $"{secret.SecretFileProperty} must be mapped onto {secret.ConfigurationKey}");
            mapping.Should().Contain(secret.SecretFileProperty,
                $"{secret.ConfigurationKey} must be sourced from SecretConfiguration.{secret.SecretFileProperty}");
        }
    }

    [Fact]
    public void FindMissing_ReportsAbsentAndBlankValues()
    {
        var present = RequiredSecretsRegistry.All.ToDictionary(s => s.ConfigurationKey, _ => "value");
        RequiredSecretsRegistry.FindMissing(key => present.GetValueOrDefault(key)).Should().BeEmpty();

        present[RequiredSecretsRegistry.All[0].ConfigurationKey] = "   ";
        RequiredSecretsRegistry.FindMissing(key => present.GetValueOrDefault(key))
            .Should().ContainSingle(secret => secret.ConfigurationKey == RequiredSecretsRegistry.All[0].ConfigurationKey,
                "whitespace is not a provisioned secret");
    }

    [Fact]
    public void TheGatewayToken_IsDeclaredForBothProcesses_FromTheSameSecret()
    {
        // The gateway stamps the token and the API verifies it. They are two
        // configuration keys over ONE secret, so they must be generated from the
        // same SecretConfiguration property or the two processes disagree and
        // every proxied request is rejected while both look healthy.
        var gateway = RequiredSecretsRegistry.Gateway
            .Should().ContainSingle(s => s.ConfigurationKey == "Gateway:Token").Subject;
        var api = RequiredSecretsRegistry.All
            .Should().ContainSingle(s => s.ConfigurationKey == "Gateway:ExpectedToken").Subject;

        gateway.SecretFileProperty.Should().Be(api.SecretFileProperty,
            "both sides of the gateway handshake must come from the same generated secret");
    }

    [Fact]
    public void TheIdentifierHmacKey_IsDeclaredPermanent()
    {
        RequiredSecretsRegistry.All
            .Single(secret => secret.ConfigurationKey == "AccountDeletion:IdentifierHmacKeyPlain")
            .Permanence.Should().Be(SecretPermanence.Permanent,
                "the deletion registry's digests are derived from it, so a replacement key silently " +
                "orphans every reservation instead of failing");
    }

    [Fact]
    public async Task EncryptedFileGenerator_WritesTheHmacKeyring_Key1Current_MirroringTheSingleKey()
    {
        // S11 (KR5 item 4): a new file starts with its keyring written out.
        var service = CreateEncryptedFileService(out _);

        await service.GenerateMissingKeysAsync(CancellationToken.None);
        var secrets = await service.LoadSecretsAsync(CancellationToken.None);

        secrets.HmacKeys.Should().ContainSingle();
        secrets.HmacKeys[1].Material.Should().Be(secrets.RefreshTokenHmacKey);
        secrets.HmacKeys[1].CreatedAtUtc.Should().NotBeNull();
        secrets.HmacCurrentKeyId.Should().Be(1);
        secrets.HmacNextKeyId.Should().Be(0);
        secrets.HmacLegacyCutoverUtc.Should().BeNull("a new deployment issues the legacy form until its first promote");
    }

    [Fact]
    public async Task EncryptedFileGenerator_WritesTheSigningKeyring_UnderTheKeysThumbprint_MirroringTheSingleKey()
    {
        // S12 (KR5 items 3 and 4): a new file starts with its signing keyring written out, the
        // key named by its RFC 7638 thumbprint, so nothing is ever migrated on this deployment.
        var service = CreateEncryptedFileService(out _);

        await service.GenerateMissingKeysAsync(CancellationToken.None);
        var secrets = await service.LoadSecretsAsync(CancellationToken.None);

        var kid = Auth.Application.Security.Keyring.SigningKeyThumbprint.OfPem(secrets.JwtPrivateKeyPem!);
        secrets.SigningCurrentKid.Should().Be(kid);
        secrets.SigningNextKid.Should().BeNull();
        secrets.SigningKeys.Should().ContainSingle().Which.Key.Should().Be(kid);
        secrets.SigningKeys[kid].PrivateKeyPem.Should().Be(secrets.JwtPrivateKeyPem);
        secrets.SigningKeys[kid].CreatedAtUtc.Should().NotBeNull();
        Auth.Application.Security.Keyring.RsaKeyringFile.Read(secrets, "auth-key-1").Value.Persisted.Should().BeTrue();
    }

    [Fact]
    public async Task EncryptedFileGenerator_NeverWritesASigningRing_IntoAFileThatHasTheSingleKey()
    {
        // An existing deployment keeps its key under Jwt:KeyId until its first keyring change:
        // a ring written on boot would rename the key, and every token's kid with it (TS1).
        var service = CreateEncryptedFileService(out _);
        var existing = new SecretFile { JwtPrivateKeyPem = KeyMaterialGenerator.GenerateRsaKeyPair().PrivateKeyPem };
        await service.SaveSecretsAsync(existing, CancellationToken.None);

        await service.GenerateMissingKeysAsync(CancellationToken.None);

        var secrets = await service.LoadSecretsAsync(CancellationToken.None);
        secrets.JwtPrivateKeyPem.Should().Be(existing.JwtPrivateKeyPem);
        secrets.SigningKeys.Should().BeEmpty();
        var migrated = Auth.Application.Security.Keyring.RsaKeyringFile.Read(secrets, "auth-key-1").Value;
        migrated.Current.Kid.Should().Be("auth-key-1");
        migrated.Persisted.Should().BeFalse();
    }

    [Fact]
    public async Task EncryptedFileGenerator_NeverWritesARing_IntoAFileThatHasTheSingleKey()
    {
        // An existing deployment's file has no ring; the generator must not invent one on
        // boot (the empty ring already means key 1 = the single key).
        var service = CreateEncryptedFileService(out _);
        var existing = new SecretFile { RefreshTokenHmacKey = KeyMaterialGenerator.GenerateHmacKeyBase64() };
        await service.SaveSecretsAsync(existing, CancellationToken.None);

        await service.GenerateMissingKeysAsync(CancellationToken.None);

        var secrets = await service.LoadSecretsAsync(CancellationToken.None);
        secrets.RefreshTokenHmacKey.Should().Be(existing.RefreshTokenHmacKey);
        secrets.HmacKeys.Should().BeEmpty();
        secrets.HmacCurrentKeyId.Should().Be(0);
    }

    [Fact]
    public void EveryRequiredSecret_OfBothProcesses_IsOwnedByTheSecretLayer()
    {
        // Review of #232 (A2): the system settings never read or write a key the secret layer owns. A required
        // secret they could hold would be replaced by a settings row, which sits after the secrets file: for the
        // forwarding key, a key the gateway does not hold, or one chosen by whoever can write that table.
        foreach (var secret in RequiredSecretsRegistry.All.Concat(RequiredSecretsRegistry.Gateway))
        {
            Auth.Application.SystemSettings.SecretOwnedKeys.IsSecretOwned(secret.ConfigurationKey)
                .Should().BeTrue($"{secret.ConfigurationKey} belongs to the secret layer");
        }
    }

    [Fact]
    public void TheVendorIssuedSecrets_AreMapped_Rotatable_OwnedAndNeverRequired()
    {
        // S13 (C10, D-T5 A): Cloudflare Turnstile's secret is issued by Cloudflare. It is mapped
        // like every secret, rotated at the vendor, owned by the secret layer, and optional: never
        // a reason to refuse a boot, so never in All.
        var mapping = File.ReadAllText(Path.Combine(
            SolutionDirectory(), "Auth.Shared", "Configuration", "DpapiSecretConfigurationProvider.cs"));

        RequiredSecretsRegistry.VendorIssued.Should().ContainSingle(secret => secret.ConfigurationKey == "BotDefense:TurnstileSecret");
        foreach (var secret in RequiredSecretsRegistry.VendorIssued)
        {
            mapping.Should().Contain($"\"{secret.ConfigurationKey}\"");
            mapping.Should().Contain(secret.SecretFileProperty);
            typeof(SecretFile).GetProperty(secret.SecretFileProperty).Should().NotBeNull();
            secret.Permanence.Should().Be(SecretPermanence.Rotatable, "Cloudflare rotates it, with two hours of overlap");
            Auth.Application.SystemSettings.SecretOwnedKeys.IsSecretOwned(secret.ConfigurationKey).Should().BeTrue();
            RequiredSecretsRegistry.All.Should().NotContain(required => required.ConfigurationKey == secret.ConfigurationKey);
        }

        RequiredSecretsRegistry.FindMissing(_ => null)
            .Should().NotContain(missing => missing.ConfigurationKey == "BotDefense:TurnstileSecret",
                "an absent vendor secret leaves the check unconfigured; it never stops the process");
    }

    [Fact]
    public void EveryVendorIssuedSecret_IsRefusedInPlaintextProduction_AndScannedByCi()
    {
        // Review of PR 167: the registry's comment promises both; a vendor secret added later
        // (S16 adds more) must not boot from a plaintext Production file, nor slip past CI.
        var guard = File.ReadAllText(Path.Combine(SolutionDirectory(), "Auth_API", "Common", "ProductionSecretGuard.cs"));
        var ci = File.ReadAllText(Path.Combine(SolutionDirectory(), "..", ".github", "workflows", "ci.yml"));
        // The scan's pattern line, not the comment above it that names the same keys.
        var crownJewels = ci.Split('\n').Single(line =>
            line.Contains("pattern='", StringComparison.Ordinal) && line.Contains("JwtPrivateKeyPem", StringComparison.Ordinal));

        foreach (var secret in RequiredSecretsRegistry.VendorIssued)
        {
            guard.Should().Contain($"\"{secret.ConfigurationKey}\"", "ProductionSecretGuard lists every vendor secret by its key");
            var leaf = secret.ConfigurationKey.Split(':').Last();
            crownJewels.Should().Contain(leaf, $"CI's crown-jewel scan names {leaf}");
            crownJewels.Should().Contain(secret.SecretFileProperty, $"CI's crown-jewel scan names {secret.SecretFileProperty}");
        }
    }

    [Fact]
    public async Task NeitherGenerator_EverMakesUpAVendorIssuedSecret()
    {
        var service = CreateEncryptedFileService(out _);
        await service.GenerateMissingKeysAsync(CancellationToken.None);
        var secrets = await service.LoadSecretsAsync(CancellationToken.None);

        var plainText = PlainTextSecretInitializer.EnsureSecrets(
            new ConfigurationBuilder().Build(), _workingDirectory, autoGenerate: true, targetFile: "appsettings.Test.local.json");

        foreach (var secret in RequiredSecretsRegistry.VendorIssued)
        {
            ReadProperty(secrets, secret.SecretFileProperty).Should().BeNullOrEmpty(
                "a value made up here would look provisioned and fail at the vendor on first use");
            plainText.ConfigValues.Should().NotContainKey(secret.ConfigurationKey);
        }
    }

    private DpapiSecretService CreateEncryptedFileService(out SecretManagementSettings settings)
    {
        settings = new SecretManagementSettings
        {
            SecretFilePath = Path.Combine(_workingDirectory, "secrets.dpapi"),
            AutoGenerateKeys = true
        };

        return new DpapiSecretService(
            new EphemeralDataProtectionProvider(),
            Options.Create(settings),
            NullLogger<DpapiSecretService>.Instance);
    }

    private static Dictionary<string, string?> Snapshot(SecretFile secrets) =>
        RequiredSecretsRegistry.All.ToDictionary(
            secret => secret.SecretFileProperty,
            secret => ReadProperty(secrets, secret.SecretFileProperty));

    private static string? ReadProperty(SecretFile secrets, string propertyName)
    {
        var property = typeof(SecretFile).GetProperty(propertyName);
        property.Should().NotBeNull(
            $"RequiredSecretsRegistry names SecretConfiguration.{propertyName}, which must exist");

        return property!.GetValue(secrets) as string;
    }

    private static string SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Auth.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Auth.sln not found above the test output directory.");
    }
}
