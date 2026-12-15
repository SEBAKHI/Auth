using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Application.Configuration;
using Auth_API.Tests.Authentication.FirstParty;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.BrowserRequests;

/// <summary>
/// OI-326 B3, read from the sources, since no test runs either host's Program.cs: where each host
/// runs the barrier (T-D4) and what may run before it, that both run the one rule, and that the
/// gateway counts apart what the barrier lets through apart (T-D5).
/// </summary>
public sealed class BrowserRequestBarrierGuardTests
{
    private const string ApiBarrier = "app.UseApiBrowserRequestBarrier(";
    private const string GatewayBarrier = "app.UseBrowserRequestBarrier(";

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
        var barrier = program.IndexOf(ApiBarrier, StringComparison.Ordinal);
        foreach (var counter in ApiCounters)
        {
            program.IndexOf(counter, StringComparison.Ordinal).Should().BeGreaterThan(barrier, "{0} counts, so it runs after the barrier", counter);
        }

        Regex.Matches(program, Regex.Escape(ApiBarrier)).Should().ContainSingle("the API runs its barrier once");
    }

    [Fact]
    public void TheGateway_RunsTheBarrier_RightAfterCors_AndBeforeTheLimiter()
    {
        var program = CodeOnly(ReadSource("API_Gateway", "Program.cs"));

        program.Should().MatchRegex(@"app\.UseCors\(\);\s*app\.UseBrowserRequestBarrier\(new BrowserRequestBarrierOptions\s*\{",
            "after CORS, so a refusal carries its headers and no preflight reaches it");
        var barrier = program.IndexOf(GatewayBarrier, StringComparison.Ordinal);
        program.IndexOf("app.UseMiddleware<ClientAssertionPresenceMiddleware>(", StringComparison.Ordinal).Should().BeGreaterThan(barrier);
        program.IndexOf("app.UseRateLimiter();", StringComparison.Ordinal).Should().BeGreaterThan(barrier);
        Regex.Matches(program, Regex.Escape(GatewayBarrier)).Should().ContainSingle();
        program.Should().Contain("Refuse = BrowserRequestBarrier.RecordRefusal,");
    }

    /// <summary>
    /// Review round 2 (R2-7): what runs before the barrier is a pinned list, from the start of the
    /// pipeline to CORS, so a middleware added there (one that counts, above all) is a decision.
    /// </summary>
    [Theory]
    [InlineData("Auth_API",
        "UseHsts", "UseForwardedHeaders", "UseMiddleware<SecurityHeadersMiddleware>", "UseSerilogRequestLogging",
        "UseAuthLocalization", "UseErrorContract", "UseMiddleware<GatewayTokenValidationMiddleware>", "UseHttpsRedirection",
        "UseStaticFiles", "UseCors")]
    [InlineData("API_Gateway",
        "UseSerilogRequestLogging", "UseAuthLocalization", "UseErrorContract", "UseMiddleware<SecurityHeadersMiddleware>",
        "UseHttpsRedirection", "UseCors")]
    public void EachHost_RunsOnlyItsPinnedMiddleware_BeforeItsBarrier(string host, params string[] pinned)
    {
        var program = CodeOnly(ReadSource(host, "Program.cs"));
        var start = program.IndexOf("var app = builder.Build();", StringComparison.Ordinal);
        var cors = program.IndexOf("app.UseCors();", StringComparison.Ordinal);
        start.Should().BePositive();
        cors.Should().BeGreaterThan(start);

        Regex.Matches(program[start..(cors + "app.UseCors();".Length)], @"\bapp\.(?<use>Use\w*)(?:<(?<type>\w+)>)?\(")
            .Select(match => match.Groups["type"].Success ? $"{match.Groups["use"].Value}<{match.Groups["type"].Value}>" : match.Groups["use"].Value)
            .Should().Equal(pinned);
    }

    /// <summary>
    /// Review round 2 (R2-6): routing runs before the barrier, as the implicit one does, so its line
    /// names the matched route's template in production as in the test host, never a raw path.
    /// </summary>
    [Theory]
    [InlineData("Auth_API", ApiBarrier)]
    [InlineData("API_Gateway", GatewayBarrier)]
    public void NeitherHost_RoutesAfterItsBarrier(string host, string barrierCall)
    {
        var program = CodeOnly(ReadSource(host, "Program.cs"));
        var barrier = program.IndexOf(barrierCall, StringComparison.Ordinal);
        barrier.Should().BePositive();

        Regex.Matches(program, @"\bUseRouting\(").Where(match => match.Index > barrier).Should().BeEmpty();
    }

    #endregion

    #region One rule

    [Fact]
    public void BothHosts_RunTheOneRule_AndNothingElseReadsFetchMetadata()
    {
        ReadSource("Auth_API", "Common", "Middleware", "ApiBrowserRequestBarrier.cs")
            .Should().Contain("app.UseBrowserRequestBarrier(new BrowserRequestBarrierOptions");

        var sources = new[] { "Auth_API", "API_Gateway", "Auth.Shared" }
            .SelectMany(project => SourceFiles(project, "*.cs"))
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
    /// gateway route names another, or turns CORS off (F7 review finding 11; round 2, R2-13).
    /// </summary>
    [Fact]
    public void NeitherHost_NamesACorsPolicyOtherThanItsDefault()
    {
        foreach (var project in new[] { "Auth_API", "API_Gateway" })
        {
            SourceFiles(project, "*.cs")
                .Where(file => Regex.IsMatch(File.ReadAllText(file), @"EnableCors|DisableCors|RequireCors|AddDefaultPolicy|AddCors\(\s*\w"))
                .Should().BeEmpty("{0} keeps one CORS policy, its provider's", project);
            ReadSource(project, "Program.cs").Should().Contain("builder.Services.AddCors();");
        }

        var settings = SourceFiles("API_Gateway", "appsettings*.json").ToList();
        settings.Should().Contain(file => Path.GetFileName(file) == "appsettings.json");
        settings.Where(file => Regex.IsMatch(File.ReadAllText(file), @"""CorsPolicy""\s*:", RegexOptions.IgnoreCase))
            .Should().BeEmpty("no gateway route names a CORS policy, in any environment's settings");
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

    /// <summary>
    /// Review round 2 (R2-17): the endpoint tests' static path is the one the API ships, so a request
    /// they call static is one the API serves as static.
    /// </summary>
    [Fact]
    public void TheTestHostsUploadsPath_IsTheImagePathTheApiShips()
    {
        using var settings = JsonDocument.Parse(ReadSource("Auth_API", "appsettings.json"));
        settings.RootElement.GetProperty("ImageStorage").GetProperty("RequestPath").GetString()
            .Should().Be(FirstPartyHost.UploadsPath)
            .And.Be(new ImageStorageSettings().RequestPath, "the settings class ships the same default");
    }

    #endregion

    private static IEnumerable<string> SourceFiles(string project, string pattern) =>
        Directory.EnumerateFiles(Path.Combine(ApiSourceScan.SolutionDirectory(), project), pattern, SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string ReadSource(params string[] relativeParts) =>
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), Path.Combine(relativeParts))).Replace("\r\n", "\n");

    private static string CodeOnly(string source) =>
        string.Join('\n', source.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
}
