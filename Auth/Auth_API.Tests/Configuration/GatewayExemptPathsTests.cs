using System.Text.Json;
using Auth.Application.Configuration;
using Auth.Application.SystemSettings;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// T2-7 of OI-332 PR 2 (TS5): an exempt-path entry that exempts a path under <c>/api/</c> is refused at save time,
/// matched as the gateway check matches (ignoring case, with or without a trailing slash). The registry shows
/// the options' fallback as the default, and the API's settings file exempts at least that list and nothing
/// under /api/. Making the file's six the one default would change the list a configuration without entries
/// runs with, a stop condition of the spec, so it waits for a decision (deviation row of 2026-12-19). The save
/// itself is tested in <c>SystemSettingsHandlerTests</c>. Deliberate breaks: the rule matched with case; the
/// registry's default apart from the fallback; red.
/// </summary>
public sealed class GatewayExemptPathsTests
{
    [Theory]
    [InlineData("/api/")]
    [InlineData("/api")]
    [InlineData("/API/v1")]
    [InlineData("/Api/v1/auth/login")]
    [InlineData(" /api/ ")]
    public void AnEntryThatReachesTheApi_IsSeen(string entry)
    {
        GatewaySettings.ExemptsApiPaths(entry).Should().BeTrue();
    }

    [Theory]
    [InlineData("/.well-known/")]
    [InlineData("/health")]
    [InlineData("/ready")]
    [InlineData("/swagger")]
    [InlineData("/openapi")]
    [InlineData("/uploads/")]
    [InlineData("/apix")]
    [InlineData("/api-docs")]
    [InlineData("/ap/")]
    public void AnEntryOutsideTheApi_IsNotSeen(string entry)
    {
        // "/apix" exempts "/apix" and "/apix/...", never "/api/...": the check adds the slash itself.
        GatewaySettings.ExemptsApiPaths(entry).Should().BeFalse();
    }

    [Fact]
    public void TheRegistrysDefault_IsTheFallback_AndTheShippedFileExemptsAtLeastIt()
    {
        var registry = (string[])SystemSettingsRegistry.Sections.Single(section => section.Key == "Gateway")
            .Fields.Single(field => field.Path == nameof(GatewaySettings.ExemptPaths)).DefaultValue!;
        using var settings = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "appsettings.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var shipped = settings.RootElement.GetProperty("Gateway").GetProperty("ExemptPaths")
            .EnumerateArray().Select(entry => entry.GetString()).ToArray();

        GatewaySettings.DefaultExemptPaths.Should().Equal(["/.well-known/", "/health", "/ready"],
            "the list a configuration without entries runs with is unchanged");
        registry.Should().Equal(GatewaySettings.DefaultExemptPaths, "the console shows the list the options fall back to");
        shipped.Should().Equal(["/.well-known/", "/health", "/ready", "/swagger", "/openapi", "/uploads/"],
            "the list a deployment runs with is unchanged");
        shipped.Should().Contain(GatewaySettings.DefaultExemptPaths);
        shipped.Should().NotContain(entry => GatewaySettings.ExemptsApiPaths(entry!));
    }
}
