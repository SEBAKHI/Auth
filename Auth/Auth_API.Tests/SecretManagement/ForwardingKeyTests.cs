using System.Text.RegularExpressions;
using Auth.Application.Configuration;
using Auth.Domain.Enums;
using Auth.Infrastructure.Security;
using Auth.Shared.Configuration;
using Auth.Shared.Http;
using Auth_API.Common;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.SecretManagement;

/// <summary>
/// T5 of OI-332 PR 1: the API Gateway's forwarding key. Both processes require it; a new secrets file is
/// generated with it; an existing file without it gets it at the API's next start, even with
/// <c>AutoGenerateKeys</c> off, once, and an existing key is never replaced. Deliberate breaks: regenerate an
/// existing key (B8), or skip the top-up while <c>AutoGenerateKeys</c> is off (B11); red.
/// </summary>
public sealed class ForwardingKeyTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "authsystem-forwarding-key-tests", Guid.NewGuid().ToString("N"));
    private readonly EphemeralDataProtectionProvider _protection = new();

    public ForwardingKeyTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leaked temp directory must never fail a test run.
        }

        GC.SuppressFinalize(this);
    }

    private string FilePath => Path.Combine(_directory, "secrets.dpapi");

    private SecretManagementSettings Settings(bool autoGenerateKeys) =>
        new() { StorageMode = "Dpapi", SecretFilePath = FilePath, AutoGenerateKeys = autoGenerateKeys };

    private DpapiSecretService Service() =>
        new(_protection, Options.Create(Settings(autoGenerateKeys: true)), NullLogger<DpapiSecretService>.Instance);

    /// <summary>A file written before OI-332: every key but the forwarding key.</summary>
    private async Task<Auth.Application.Configuration.SecretConfiguration> AFileWithoutTheKeyAsync()
    {
        var service = Service();
        await service.GenerateMissingKeysAsync(CancellationToken.None);
        var secrets = await service.LoadSecretsAsync(CancellationToken.None);
        secrets.GatewayForwardingKey = null;
        await service.SaveSecretsAsync(secrets, CancellationToken.None);
        return await service.LoadSecretsAsync(CancellationToken.None);
    }

    /// <summary>The configuration a start builds: the file layered over the rest.</summary>
    private ConfigurationManager AStart()
    {
        var configuration = new ConfigurationManager();
        Auth.Infrastructure.Configuration.SecretConfigurationExtensions.AddDpapiSecrets(configuration, _protection, FilePath);
        return configuration;
    }

    private async Task<string?> KeyInTheFileAsync() =>
        (await Service().LoadSecretsAsync(CancellationToken.None)).GatewayForwardingKey;

    [Fact]
    public void BothProcesses_RequireTheKey_UnderOneName()
    {
        foreach (var list in new[] { RequiredSecretsRegistry.All, RequiredSecretsRegistry.Gateway })
        {
            list.Should().ContainSingle(secret => secret.ConfigurationKey == ForwardedForProof.KeyConfigurationKey)
                .Which.Should().Match<RequiredSecret>(secret =>
                    secret.SecretFileProperty == nameof(Auth.Shared.Configuration.SecretConfiguration.GatewayForwardingKey)
                    && secret.Permanence == SecretPermanence.Rotatable);
        }
    }

    [Fact]
    public void TheGateway_WithoutTheKey_RefusesToStartOutsideDevelopment_NamingIt()
    {
        var program = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "API_Gateway", "Program.cs"));

        program.Should().MatchRegex(
            @"var missingGatewaySecrets = RequiredSecretsRegistry\.FindMissing\(\s*key => builder\.Configuration\[key\], RequiredSecretsRegistry\.Gateway\);\s*" +
            @"if \(missingGatewaySecrets\.Count > 0 && !builder\.Environment\.IsDevelopment\(\)\)\s*\{\s*throw new InvalidOperationException\(\s*" +
            @"\$""Refusing to start: missing required secret\(s\) \[\{string\.Join\("", "", missingGatewaySecrets\.Select\(s => s\.ConfigurationKey\)\)\}\]",
            "the gateway's list holds the key (above), and a missing one stops the start and is named");
    }

    [Fact]
    public async Task ANewFile_IsGeneratedWithTheKey()
    {
        await Service().GenerateMissingKeysAsync(CancellationToken.None);

        var key = await KeyInTheFileAsync();
        key.Should().NotBeNullOrWhiteSpace();
        Convert.FromBase64String(key!).Should().HaveCount(32, "32 random bytes");
        AStart()[ForwardedForProof.KeyConfigurationKey].Should().Be(key);
    }

    [Fact]
    public async Task AnExistingFileWithoutTheKey_GetsIt_EvenWithAutoGenerateKeysOff()
    {
        var before = await AFileWithoutTheKeyAsync();
        var start = AStart();
        start[ForwardedForProof.KeyConfigurationKey].Should().BeNull();

        ForwardingKeyTopUp.Run(start, _protection, Settings(autoGenerateKeys: false))
            .Should().Be(ForwardingKeyTopUp.Outcome.Written, "deployments run with AutoGenerateKeys off after their first start");

        var after = await Service().LoadSecretsAsync(CancellationToken.None);
        after.GatewayForwardingKey.Should().NotBeNullOrWhiteSpace();
        start[ForwardedForProof.KeyConfigurationKey].Should().Be(after.GatewayForwardingKey, "the process runs with the key the file holds");
        after.JwtPrivateKeyPem.Should().Be(before.JwtPrivateKeyPem, "the top-up writes this key and nothing else");
        after.GatewayToken.Should().Be(before.GatewayToken);
        after.AccountDeletionIdentifierHmacKey.Should().Be(before.AccountDeletionIdentifierHmacKey);
        after.RefreshTokenHmacKey.Should().Be(before.RefreshTokenHmacKey);
    }

    [Fact]
    public async Task TheNextStart_FindsTheKey_AndWritesNothing()
    {
        await AFileWithoutTheKeyAsync();
        ForwardingKeyTopUp.Run(AStart(), _protection, Settings(autoGenerateKeys: false));
        var written = await KeyInTheFileAsync();

        ForwardingKeyTopUp.Run(AStart(), _protection, Settings(autoGenerateKeys: false))
            .Should().Be(ForwardingKeyTopUp.Outcome.Present);

        (await KeyInTheFileAsync()).Should().Be(written, "a key is generated once");
    }

    [Fact]
    public async Task AKeyAnotherProcessWrote_IsTaken_NeverReplaced()
    {
        await AFileWithoutTheKeyAsync();
        // This process loads the file, then another process writes the key before this one does.
        var stale = AStart();
        stale[ForwardedForProof.KeyConfigurationKey].Should().BeNull();
        ForwardingKeyTopUp.Run(AStart(), _protection, Settings(autoGenerateKeys: true)).Should().Be(ForwardingKeyTopUp.Outcome.Written);
        var theOthers = await KeyInTheFileAsync();

        ForwardingKeyTopUp.Run(stale, _protection, Settings(autoGenerateKeys: true))
            .Should().Be(ForwardingKeyTopUp.Outcome.WrittenByAnotherProcess);

        (await KeyInTheFileAsync()).Should().Be(theOthers, "two processes starting together end on one key");
        stale[ForwardedForProof.KeyConfigurationKey].Should().Be(theOthers);
    }

    [Fact]
    public void WithoutAFile_NothingIsWritten()
    {
        ForwardingKeyTopUp.Run(new ConfigurationManager(), _protection, Settings(autoGenerateKeys: false))
            .Should().Be(ForwardingKeyTopUp.Outcome.NoFile);

        File.Exists(FilePath).Should().BeFalse("a new file is the first-start generator's, with every key");
    }

    [Fact]
    public void ThePlainTextGenerator_AddsTheKey_AndNeverAsksTheDatabase()
    {
        var target = Path.Combine(_directory, "appsettings.Development.local.json");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:PrivateKeyPem"] = "present",
                ["Jwt:RefreshTokenHmacKeyPlain"] = "present",
                ["Gateway:ExpectedToken"] = "present",
                ["AccountDeletion:IdentifierHmacKeyPlain"] = "present",
            })
            .Build();
        IReadOnlyCollection<GeneratedSecret>? checkedWithTheDatabase = null;

        var result = PlainTextSecretInitializer.EnsureSecrets(
            configuration, _directory, autoGenerate: true, target, beforeGenerate: secrets => checkedWithTheDatabase = secrets);

        result.GeneratedKeys.Should().Equal(ForwardedForProof.KeyConfigurationKey);
        result.ConfigValues[ForwardedForProof.KeyConfigurationKey].Should().NotBeNullOrWhiteSpace();
        checkedWithTheDatabase.Should().NotBeNull().And.BeEmpty("nothing stored derives from the forwarding key (X03)");
    }

    [Fact]
    public void TheKey_HasNoImportEndpoint_AndNoImportOperation()
    {
        var controller = File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth_API", "Modules", "Administration", "Controllers", "SecretsController.cs"));

        controller.Should().NotContain("import/forwarding-key", "the key never passes through an administrator's browser");
        Enum.GetNames<SecretOperation>().Should().NotContain(name => name.StartsWith("Import", StringComparison.Ordinal)
            && name.Contains("Forwarding", StringComparison.Ordinal));
    }

    /// <summary>
    /// The top-up is not inside the AutoGenerateKeys condition of the deletion-key top-up beside it, and its
    /// line names the key, never its value.
    /// </summary>
    [Fact]
    public void Program_RunsTheTopUp_Unconditionally_AndLogsTheKeysName()
    {
        var program = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "Program.cs"))
            .Replace("\r\n", "\n");

        program.Should().MatchRegex(
            @"\n    StartupStep\.Run\(\n        ""forwarding-key top-up"",",
            "a step of the encrypted-file branch itself, at its top level, never under an if");
        program.Should().MatchRegex(
            @"Log\.Warning\(\s*""Provisioned the missing API Gateway forwarding key \(\{Key\}\)[^;]*?ForwardedForProof\.KeyConfigurationKey, secretManagementSettings\.SecretFilePath\);");
        Regex.Matches(program, @"ForwardingKeyTopUp\.Run\(").Count.Should().Be(1);
    }
}
