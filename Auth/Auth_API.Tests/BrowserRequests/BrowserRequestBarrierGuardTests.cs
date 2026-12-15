using System.Text.Json;
using System.Text.RegularExpressions;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.BrowserRequests;

/// <summary>
/// OI-326 B3, read from the sources, since no test runs either host's Program.cs: where each host
/// runs the barrier (T-D4), that both run the one rule, and that the gateway counts apart what the
/// barrier lets through apart (T-D5).
/// </summary>
public sealed class BrowserRequestBarrierGuardTests
{
    private static readonly string[] ApiCounters =
    [
        "app.UseMiddleware<SignInAllowanceMiddleware>();",
        "app.UseMiddleware<PasskeyLookupAllowanceMiddleware>();",
        "app.UseMiddleware<ApplicationReadClassificationMiddleware>();",
        "app.UseMiddleware<TokenClientClassificationMiddleware>();",
        "app.UseRateLimiter();",
    ];

    #region T-D4: the position

    [Fact]
    public void TheApi_RunsTheBarrier_RightAfterCors_AndBeforeAnythingThatCounts()
    {
        var program = CodeOnly(ReadSource("Auth_API", "Program.cs"));

        program.Should().MatchRegex(@"app\.UseCors\(\);\s*app\.UseApiBrowserRequestBarrier\(imageStorageSettings\.RequestPath\);",
            "after CORS, so a refusal carries its headers and no preflight reaches it");
        var barrier = program.IndexOf("app.UseApiBrowserRequestBarrier(", StringComparison.Ordinal);
        foreach (var counter in ApiCounters)
        {
            program.IndexOf(counter, StringComparison.Ordinal).Should().BeGreaterThan(barrier, "{0} counts, so it runs after the barrier", counter);
        }

        Regex.Matches(program, @"BrowserRequestBarrier").Should().ContainSingle();
    }

    [Fact]
    public void TheGateway_RunsTheBarrier_RightAfterCors_AndBeforeTheLimiter()
    {
        var program = CodeOnly(ReadSource("API_Gateway", "Program.cs"));

        program.Should().MatchRegex(@"app\.UseCors\(\);\s*app\.UseBrowserRequestBarrier\(new BrowserRequestBarrierOptions\s*\{",
            "after CORS, so a refusal carries its headers and no preflight reaches it");
        var barrier = program.IndexOf("app.UseBrowserRequestBarrier(", StringComparison.Ordinal);
        program.IndexOf("app.UseMiddleware<ClientAssertionPresenceMiddleware>(", StringComparison.Ordinal).Should().BeGreaterThan(barrier);
        program.IndexOf("app.UseRateLimiter();", StringComparison.Ordinal).Should().BeGreaterThan(barrier);
        Regex.Matches(program, @"app\.UseBrowserRequestBarrier\(").Should().ContainSingle();
        program.Should().Contain("Refuse = BrowserRequestBarrier.RecordRefusal,");
    }

    #endregion

    #region One rule

    [Fact]
    public void BothHosts_RunTheOneRule_AndNothingElseReadsFetchMetadata()
    {
        ReadSource("Auth_API", "Common", "Middleware", "ApiBrowserRequestBarrier.cs")
            .Should().Contain("app.UseBrowserRequestBarrier(new BrowserRequestBarrierOptions");

        var sources = new[] { "Auth_API", "API_Gateway", "Auth.Shared" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(ApiSourceScan.SolutionDirectory(), project), "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(file => (Name: Path.GetFileName(file), Source: File.ReadAllText(file)))
            .ToList();
        sources.Should().HaveCountGreaterThan(100, "the scan must reach both hosts' sources");

        sources.Where(file => file.Source.Contains("Sec-Fetch-", StringComparison.OrdinalIgnoreCase)).Select(file => file.Name)
            .Should().Equal(["BrowserRequestRule.cs"], "the rule alone reads Fetch Metadata");
        sources.Where(file => file.Source.Contains("BrowserRequestRule.Judge(", StringComparison.Ordinal)).Select(file => file.Name)
            .Should().Equal(["BrowserRequestBarrier.cs"], "the one middleware alone applies it");
    }

    /// <summary>
    /// The barrier reads each host's default CORS policy, which only holds while no endpoint and no
    /// gateway route names another (F7 review, finding 11).
    /// </summary>
    [Fact]
    public void NeitherHost_NamesACorsPolicyOtherThanItsDefault()
    {
        foreach (var project in new[] { "Auth_API", "API_Gateway" })
        {
            var root = Path.Combine(ApiSourceScan.SolutionDirectory(), project);
            Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Where(file => Regex.IsMatch(File.ReadAllText(file), @"EnableCors|RequireCors|AddDefaultPolicy|AddCors\(\s*\w"))
                .Should().BeEmpty("{0} keeps one CORS policy, its provider's", project);
            ReadSource(project, "Program.cs").Should().Contain("builder.Services.AddCors();");
        }

        ReadSource("API_Gateway", "appsettings.json").Should().NotContain("\"CorsPolicy\"");
    }

    #endregion

    #region T-D5: counted apart at the gateway

    [Fact]
    public void TheGateway_CountsWhatTheBarrierLetsThroughApart_InTheGlobalBucketAndTheAuthPolicy()
    {
        var program = ReadSource("API_Gateway", "Program.cs");
        const string apart = "BrowserRequestBarrier.PartitionPrefix($\"v{SettingsVersion(context)}:\", context)";

        var global = program[program.IndexOf("var globalLimiter = ", StringComparison.Ordinal)..program.IndexOf("options.GlobalLimiter = globalLimiter;", StringComparison.Ordinal)];
        CodeOnly(global).Should().Contain(apart, "uploaded content and the framed silent sign-in have their own partition of the global bucket");

        var auth = program[program.IndexOf("options.AddPolicy(\"auth\"", StringComparison.Ordinal)..];
        auth = auth[..auth.IndexOf("options.AddPolicy(", 1, StringComparison.Ordinal)];
        CodeOnly(auth).Should().Contain(apart, "and the framed silent sign-in its own partition of auth");

        CodeOnly(program).Should().Contain("BrowserRequestBarrier.CountedApart(context.HttpContext) is { } apart ? \":\" + apart : \"\"",
            "a refusal in a partition apart is named so, never as the network's");
    }

    [Fact]
    public void TheGatewaysStaticRoute_IsTheUploadsRoute_WhichOnlyTheGlobalBucketCounts()
    {
        CodeOnly(ReadSource("API_Gateway", "Program.cs"))
            .Should().Contain("IsStatic = context => context.Request.Path.StartsWithSegments(\"/uploads\"),",
                "the uploads route's path, whatever the route is named (F7 review, finding 6)");

        using var settings = JsonDocument.Parse(ReadSource("API_Gateway", "appsettings.json"));
        var route = settings.RootElement.GetProperty("ReverseProxy").GetProperty("Routes").GetProperty("uploads-route");
        route.GetProperty("Match").GetProperty("Path").GetString().Should().Be("/uploads/{**catch-all}");
        route.TryGetProperty("RateLimiterPolicy", out _).Should().BeFalse("the global bucket alone counts it, in its partition apart");
    }

    #endregion

    private static string ReadSource(params string[] relativeParts) =>
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), Path.Combine(relativeParts))).Replace("\r\n", "\n");

    private static string CodeOnly(string source) =>
        string.Join('\n', source.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
}
