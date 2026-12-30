using System.Text.Json;
using Auth.Application.Configuration;
using Auth.Application.SystemSettings;
using Auth_API.Common.Middleware;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// T2-7 of OI-332 PR 2 (TS5): an exempt-path entry that exempts a path under <c>/api/</c> is refused at save time,
/// matched as the gateway check matches (ignoring case, with or without a trailing slash). One default list, the six
/// the API's settings file ships, held equal in the registry, the options' fallback and the file (decided
/// 2026-12-19, R2-19), none of it under /api/. Deliberate break: the options back to their former three; red. The save
/// itself is tested in <c>SystemSettingsHandlerTests</c>. Deliberate breaks: the rule matched with case; the
/// registry's default apart from the fallback; red. Review of #234 (R2-4): the check and the rule share one
/// matcher, run here through the check itself against entries and paths that come close to /api/. Deliberate
/// breaks: the rule restated apart from the matcher, without its "/"; an entry without a slash matched as a
/// plain prefix; red. An entry that ends in "/" matches ignoring case as well (R2-22). Deliberate break: that branch
/// matched with case; red.
/// </summary>
public sealed class GatewayExemptPathsTests
{
    [Theory]
    [InlineData("/api/")]
    [InlineData("/api")]
    [InlineData("/API/v1")]
    [InlineData("/Api/v1/auth/login")]
    [InlineData(" /api/ ")]
    [InlineData("/")]
    [InlineData("/API/")]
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
    public void TheRegistry_TheOptionsFallback_AndTheShippedFile_HoldOneList()
    {
        var registry = (string[])SystemSettingsRegistry.Sections.Single(section => section.Key == "Gateway")
            .Fields.Single(field => field.Path == nameof(GatewaySettings.ExemptPaths)).DefaultValue!;
        using var settings = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "appsettings.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var shipped = settings.RootElement.GetProperty("Gateway").GetProperty("ExemptPaths")
            .EnumerateArray().Select(entry => entry.GetString()).ToArray();

        shipped.Should().Equal(["/.well-known/", "/health", "/ready", "/swagger", "/openapi", "/uploads/"],
            "the list a deployment runs with is unchanged");
        GatewaySettings.DefaultExemptPaths.Should().Equal(shipped,
            "an emptied list or a configuration without entries runs with the list the file ships");
        registry.Should().Equal(GatewaySettings.DefaultExemptPaths, "the console shows the list the options fall back to");
    }

    // Paths that come close to /api/ without being under it, and paths under it in other cases.
    private static readonly string[] Probes =
    [
        "/", "/a", "/ap", "/ap/", "/api", "/api/", "/API/", "/api/v1", "/Api/v1/auth/login", "/api/v1/users/",
        "/apix", "/apix/v1", "/api;", "/api;/v1", "//api", "//api/v1", "/%61pi", "/%61pi/v1",
        "/health", "/health/live", "/.well-known/openid-configuration", "/ready",
    ];

    /// <summary>The entries of the parity test: the near misses of the review, as entries too, and the shipped ones.</summary>
    public static TheoryData<string> Entries =>
    [
        "/", "/api", "/api/", "/API/v1", "/api/v1/", " /api/ ", "/a", "/a/", "/ap", "/ap/", "/apix", "/apix/",
        "/api;", "//api", "/%61pi", "/%61pi/", "api", "api/", "/health", "/.well-known/", "/ready", "/swagger",
        "/uploads/", "", "   ",
    ];

    [Theory]
    [InlineData("/api", "/api", true)]
    [InlineData("/api", "/api/v1", true)]
    [InlineData("/api", "/API/V1", true)]
    [InlineData("/api", "/a", false)]
    [InlineData("/api", "/ap", false)]
    [InlineData("/api", "/ap/", false)]
    [InlineData("/api", "/apix", false)]
    [InlineData("/api", "/api;", false)]
    [InlineData("/api", "//api", false)]
    // The server decodes the path before any middleware runs, so /%61pi reaches the check as /api; an entry
    // written encoded meets the decoded path, and exempts nothing under /api/.
    [InlineData("/api", "/%61pi", true)]
    [InlineData("/%61pi", "/api/v1", false)]
    [InlineData("/%61pi/", "/%61pi/v1", false)]
    [InlineData("/ap", "/api/v1", false)]
    [InlineData("/a/", "/api/v1", false)]
    [InlineData("/api/", "/api", false)]
    [InlineData("/api/", "/api/v1", true)]
    // An entry that ends in "/" matches ignoring case too (review of #234, R2-22).
    [InlineData("/UPLOADS/", "/uploads/logo.png", true)]
    [InlineData("/API/", "/api/v1/x", true)]
    [InlineData("/", "/api/v1", true)]
    [InlineData("", "/api/v1", false)]
    public async Task TheCheck_ExemptsWhatTheRuleSays_AndNoNearMiss(string entry, string path, bool exempt)
    {
        GatewaySettings.ExemptPathMatches(entry, AsTheCheckSeesIt(path)).Should().Be(exempt);
        (await TheCheckLetsThrough(entry, path)).Should().Be(exempt, "the check applies the same matcher");
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task TheRule_SeesAnEntry_ExactlyWhenTheCheckExemptsAPathUnderApi(string entry)
    {
        var exempted = new List<string>();
        foreach (var path in Probes)
        {
            if (await TheCheckLetsThrough(entry, path))
            {
                exempted.Add(path);
            }
        }

        GatewaySettings.ExemptsApiPaths(entry).Should().Be(
            exempted.Any(path => AsTheCheckSeesIt(path).StartsWith("/api/", StringComparison.OrdinalIgnoreCase)),
            $"the check lets through without a token: [{string.Join(", ", exempted)}]");
    }

    // A path as the server hands it to the check: percent-decoded, as Kestrel and IIS decode it before any
    // middleware runs (an encoded slash excepted), so /%61pi arrives as /api.
    private static string AsTheCheckSeesIt(string path) => PathString.FromUriComponent(path).Value!;

    // The gateway check itself, with the entry as the bound list holds it (SettingsArrayNormalizer), on a request
    // that carries no token and the path as the server hands it over: true when it passes the request on.
    private static async Task<bool> TheCheckLetsThrough(string entry, string path)
    {
        var passed = false;
        var check = new GatewayTokenValidationMiddleware(
            _ => { passed = true; return Task.CompletedTask; },
            TestRefusalTally.New(),
            NullLogger<GatewayTokenValidationMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        context.Request.Path = PathString.FromUriComponent(path);

        await check.InvokeAsync(context, TestHelpers.CreateOptions(new GatewaySettings
        {
            ValidationEnabled = true,
            ExpectedToken = "expected-token",
            ExemptPaths = SettingsArrayNormalizer.Resolve([entry], []),
        }));

        return passed;
    }
}
