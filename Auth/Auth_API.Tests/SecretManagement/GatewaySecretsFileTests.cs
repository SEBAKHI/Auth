using System.Reflection;
using System.Text.RegularExpressions;
using Auth.Application.SystemSettings;
using Auth.Shared.Configuration;
using Auth_API.Common;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace Auth_API.Tests.SecretManagement;

/// <summary>
/// T6 of OI-334 (in OI-332 PR 1): an empty secrets-file path is the default file in every host, and both
/// hosts refuse a plaintext gateway token or forwarding key in Production. Deliberate breaks: keep an empty
/// string as a path (B6), or drop Gateway:Token from the guard (B7); red.
/// </summary>
public sealed class GatewaySecretsFileTests
{
    private static readonly string[] GatewaySecrets =
        ["Gateway:Token", "Gateway:ExpectedToken", "Gateway:ForwardingKey", "Gateway:EdgeSecret"];

    private static IConfiguration Configuration(string key, string? value) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();

    /// <summary>The file the source added by <c>AddDpapiSecrets</c> reads.</summary>
    private static string LoadedPath(string? configured)
    {
        var builder = new ConfigurationBuilder().AddDpapiSecrets(new EphemeralDataProtectionProvider(), configured);
        var source = builder.Sources.OfType<DpapiSecretConfigurationSource>().Single();
        return (string)typeof(DpapiSecretConfigurationSource)
            .GetField("_secretFilePath", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(source)!;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyPath_LoadsTheDefaultFile(string? configured)
    {
        LoadedPath(configured).Should().Be(SecretConfigurationExtensions.GetDefaultSecretFilePath(),
            "the gateway passes the configured value as it is, and \"\" used to load no file at all (OI-334)");
    }

    [Fact]
    public void ANamedPath_IsTheFileLoaded()
    {
        var named = Path.Combine(Path.GetTempPath(), "secrets", "secrets.dpapi");

        LoadedPath(named).Should().Be(named);
        SecretConfigurationExtensions.ResolveSecretFilePath(named).Should().Be(named);
    }

    [Fact]
    public void TheGateway_LoadsTheConfiguredPath_ThroughTheLoader()
    {
        var program = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "API_Gateway", "Program.cs"));

        program.Should().MatchRegex(
            @"builder\.Configuration\.AddDpapiSecrets\(\s*dataProtectionProvider,\s*builder\.Configuration\[""SecretManagement:SecretFilePath""\],",
            "an empty value is resolved by the loader, as it is for the API");
    }

    [Theory]
    [InlineData("Gateway:Token")]
    [InlineData("Gateway:ExpectedToken")]
    [InlineData("Gateway:ForwardingKey")]
    [InlineData("Gateway:EdgeSecret")]
    public void APlaintextGatewaySecret_IsRefusedInProduction_ByBothHosts(string key)
    {
        var configuration = Configuration(key, "a-plaintext-value");

        var api = () => ProductionSecretGuard.EnsureNoPlaintextSecrets(configuration, isProduction: true);
        var gateway = () => GatewaySecretGuard.EnsureNoneInPlaintext(configuration, isProduction: true);

        api.Should().Throw<InvalidOperationException>().WithMessage($"*{key}*");
        gateway.Should().Throw<InvalidOperationException>().WithMessage($"*{key}*")
            .Which.Message.Should().NotContain("a-plaintext-value", "the refusal names the key, never its value");
    }

    [Theory]
    [InlineData("Gateway:Token", "")]
    [InlineData("Gateway:Token", "   ")]
    [InlineData("Gateway:ExpectedToken", "")]
    [InlineData("Gateway:ForwardingKey", " ")]
    [InlineData("Gateway:EdgeSecret", "")]
    public void AnEmptyOrBlankValue_IsAccepted(string key, string value)
    {
        // The shipped API Gateway appsettings.json carries "Token": "" on purpose.
        var configuration = Configuration(key, value);

        var api = () => ProductionSecretGuard.EnsureNoPlaintextSecrets(configuration, isProduction: true);
        var gateway = () => GatewaySecretGuard.EnsureNoneInPlaintext(configuration, isProduction: true);

        api.Should().NotThrow();
        gateway.Should().NotThrow();
    }

    /// <summary>
    /// Review of #234 (R2-36): every secret the gateway loads from the secrets file, and every one the guard refuses in
    /// plaintext, belongs to the secret layer, so no system-settings row can sit above the file and replace it.
    /// Deliberate break: Gateway:EdgeSecret removed from SecretOwnedKeys; red.
    /// </summary>
    [Fact]
    public void EveryGatewaySecret_IsOwnedByTheSecretLayer()
    {
        DpapiSecretFilters.Gateway.Concat(GatewaySecretGuard.PlaintextRefusedKeys).Distinct()
            .Should().NotBeEmpty()
            .And.OnlyContain(key => SecretOwnedKeys.IsSecretOwned(key), "a settings row must never replace a gateway secret");
    }

    [Fact]
    public void OutsideProduction_NothingIsRefused()
    {
        foreach (var key in GatewaySecrets)
        {
            var configuration = Configuration(key, "a-development-value");

            ((Action)(() => ProductionSecretGuard.EnsureNoPlaintextSecrets(configuration, isProduction: false))).Should().NotThrow();
            ((Action)(() => GatewaySecretGuard.EnsureNoneInPlaintext(configuration, isProduction: false))).Should().NotThrow();
        }
    }

    [Fact]
    public void TheGateway_ChecksBeforeItLayersTheSecretsFile()
    {
        var program = ProgramText.WithoutComments("API_Gateway");

        // In its own startup step since OI-332 PR 2, so a refusal is one Fatal line.
        var check = System.Text.RegularExpressions.Regex.Match(program,
            @"StartupStep\.Run\(\s*""production plaintext-secret check"",\s*" +
            @"\(\) => GatewaySecretGuard\.EnsureNoneInPlaintext\(builder\.Configuration, builder\.Environment\.IsProduction\(\)\)\);");
        check.Success.Should().BeTrue();
        check.Index.Should().BeLessThan(program.IndexOf("AddDpapiSecrets(", StringComparison.Ordinal),
            "the file supplies the same keys decrypted, which the check must not see");
    }

    /// <summary>
    /// The CI half of T6. The text step could not see the gateway's own key, "Token", without refusing every
    /// unrelated "Token" in any JSON file; the JSON step names it by section, and its self-test proves it.
    /// </summary>
    [Fact]
    public void CiRefusesAGatewaySecretInATrackedSettingsFile()
    {
        var root = Path.Combine(ApiSourceScan.SolutionDirectory(), "..");
        var ci = File.ReadAllText(Path.Combine(root, ".github", "workflows", "ci.yml"));
        var crownJewels = ci.Split('\n').Single(line =>
            line.Contains("pattern='", StringComparison.Ordinal) && line.Contains("JwtPrivateKeyPem", StringComparison.Ordinal));
        crownJewels.Should().Contain("|ForwardingKey|").And.Contain("|GatewayForwardingKey|")
            .And.Contain("|EdgeSecret|").And.Contain("|GatewayEdgeSecret|");

        var json = File.ReadAllText(Path.Combine(root, "Tools", "check-secret-json.mjs"));
        var line = json.Split('\n').Single(l => l.StartsWith("const GATEWAY_SECRETS", StringComparison.Ordinal));
        foreach (var key in GatewaySecrets)
        {
            line.Should().Contain($"\"{key.ToLowerInvariant()}\"");
        }

        Regex.IsMatch(json, @"\[""a gateway token at the gateway"", \{ Gateway: \{ Token: ""a-filled-token"" \} \}\]")
            .Should().BeTrue("the self-test refuses the gateway's own key");
    }
}
