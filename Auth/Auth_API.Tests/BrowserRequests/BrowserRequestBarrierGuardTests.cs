using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Application.Configuration;
using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Authentication.FirstParty;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;

namespace Auth_API.Tests.BrowserRequests;

/// <summary>
/// OI-326 B3, read from the sources, since no test runs either host's Program.cs: where each host
/// runs the barrier (T-D4) and what may run before it, that both run the one rule, and that each
/// host counts apart what the barrier lets through apart (T-D5; review round 3: every bucket at the
/// gateway, the authorize and token policies at the API).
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
    // OI-332 PR 2: the gateway's EdgeTrust first, by its mode, before anything reads the connection's address:
    // UseEdgeTrust adds EdgeClientMiddleware or ForwardedHeadersSeenMiddleware (EdgeTrustTests.TheEdgeStep_IsTheModesOwn).
    [InlineData("API_Gateway",
        "UseEdgeTrust",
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
    public void BothHosts_RunTheOneRule_AndNothingElseJudgesByFetchMetadata()
    {
        ReadSource("Auth_API", "Common", "Middleware", "ApiBrowserRequestBarrier.cs")
            .Should().Contain("app.UseBrowserRequestBarrier(new BrowserRequestBarrierOptions");

        var sources = new[] { "Auth_API", "API_Gateway", "Auth.Shared" }
            .SelectMany(project => SourceFiles(project, "*.cs"))
            .Select(file => (Name: Path.GetFileName(file), Source: File.ReadAllText(file)))
            .ToList();
        sources.Should().HaveCountGreaterThan(100, "the scan must reach both hosts' sources");

        // The names of the headers stand in the rule alone, so every other reader takes them from there.
        var readers = new Regex(@"\bBrowserRequestRule\.(?:Mode|Site|Dest|Purpose)Header\b");
        sources.Where(file => Regex.IsMatch(CodeOnly(file.Source), "Sec-Fetch-", RegexOptions.IgnoreCase)).Select(file => file.Name)
            .Should().Equal(["BrowserRequestRule.cs"], "the rule alone names the Fetch Metadata headers");
        sources.Where(file => readers.IsMatch(CodeOnly(file.Source))).Select(file => file.Name).Order(StringComparer.Ordinal)
            .Should().Equal(["BrowserRequestBarrier.cs", "ProblemPageWriter.cs"],
                "beside the rule, the barrier's line writes them, and the page of an answer that is already decided asks one of them");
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

    #region T-D5: counted apart at each host

    [Fact]
    public void TheGateway_CountsWhatTheBarrierLetsThroughApart_InEveryBucket()
    {
        var program = ReadSource("API_Gateway", "Program.cs");
        var limiter = CodeOnly(program[program.IndexOf("builder.Services.AddRateLimiter(", StringComparison.Ordinal)..program.IndexOf("options.OnRejected", StringComparison.Ordinal)]);

        var prefixes = Regex.Matches(limiter, @"\$""v\{SettingsVersion\(context\)\}:").Count;
        Regex.Matches(limiter, @"BrowserRequestBarrier\.PartitionPrefix\(\$""v\{SettingsVersion\(context\)\}:(assertion:)?"", context\)").Count
            .Should().Be(prefixes, "every per-network bucket takes the barrier's partition (round 3, row 475 (b))");

        // The buckets that may count a person, built by GatewayPartitions (review of #231, R2-7): each takes the
        // Prefix helper, which takes the barrier's partition, or the assertion bucket's own.
        var partitions = Gateway.GatewayLimiterSource.Partitions;
        var shared = Regex.Matches(partitions, @"\.FixedWindow\(").Count;
        (Regex.Matches(partitions, @"\.FixedWindow\(\s*Prefix\(settingsVersion, context\),").Count
            + Regex.Matches(partitions, @"\.FixedWindow\(\s*BrowserRequestBarrier\.PartitionPrefix\(\$""v\{settingsVersion\}:assertion:"", context\),").Count)
            .Should().Be(shared, "every bucket of the shared builders takes the barrier's partition");
        partitions.Should().Contain(Gateway.GatewayLimiterSource.PrefixHelper);
        (prefixes + shared).Should().BeGreaterThanOrEqualTo(10, "the global bucket and every route policy's buckets");

        CodeOnly(program).Should().Contain("BrowserRequestBarrier.CountedApart(context.HttpContext) is { } apart ? \":\" + apart : \"\"",
            "a refusal in a partition apart is named so, never as the network's");
        CodeOnly(program).Should().Contain("IsNavigableFromOtherSites = context => CrossSiteNavigationTargets.Contains(context.Request),",
            "the edge reads the list the API's marks are held to (CrossSiteNavigationTargetsGuardTests)");
    }

    /// <summary>
    /// R1 (OI-326 PR E), which replaced the API's authorize policy: a pending request counts in the partition
    /// the barrier counts it apart in, and a refusal there is named so; since R2-10 (owner, row 487) so does a
    /// code a live session is issued. The keys themselves: <c>AuthorizationRequestLimitsTests</c>.
    /// </summary>
    [Fact]
    public void R1_CountsWhatTheBarrierLetsThroughApart_AndItsRefusalSaysSo()
    {
        var limits = CodeOnly(ReadSource("Auth_API", "Common", "RateLimiting", "AuthorizationRequestLimits.cs"));

        limits.Should().Contain("BrowserRequestBarrier.PartitionPrefix(string.Empty, context)",
            "a navigation from another site and a framed silent sign-in count apart (rows 475 and 476)");
        limits.Should().Contain("codes.TryTake(BrowserRequestBarrier.PartitionPrefix(string.Empty, context), userId, out var retryAfter)",
            "the code a live session is issued counts in its class too (row 487)");
        limits.Should().Contain("BrowserRequestBarrier.CountedApart(context) is { } apart ? \":\" + apart : \"\"",
            "a refusal in a partition apart is named so, as at the gateway");
        limits.Should().Contain("PendingLimiter + Apart(Request())").And.Contain("CodeLimiter + Apart(context)",
            "R1's refusal and the code budget's both carry the class");
        CodeOnly(ReadSource("Auth_API", "Common", "RateLimiting", "RateLimitRefusal.cs"))
            .Should().Contain("BrowserRequestBarrier.CountedApart(context.HttpContext) is { } apart ? \":\" + apart : \"\"",
                "a refusal of the limiter in a partition apart is named so too");
    }

    [Theory]
    [InlineData("navigate", "document", "cross-site-navigation")]
    [InlineData("navigate", "iframe", "framed-sign-out")]
    public async Task TheApisTokenPolicy_CountsAnEndSessionTheBarrierLetsThroughApart_InItsOwnPartition(string mode, string dest, string partition)
    {
        // Program.cs partitions the token policy by TokenRequestClass.Of(httpContext) (pinned by
        // TokenBudgetPerApplicationGuardTests); this is what that reads for an end-session from another site.
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Path = "/api/v1/Auth/end-session";
        context.Request.Headers[BrowserRequestRule.ModeHeader] = mode;
        context.Request.Headers[BrowserRequestRule.SiteHeader] = "cross-site";
        context.Request.Headers[BrowserRequestRule.DestHeader] = dest;
        await new BrowserRequestBarrierMiddleware(
                _ => Task.CompletedTask,
                new BrowserRequestBarrierOptions
                {
                    IsStatic = _ => false,
                    IsNavigableFromOtherSites = _ => true,
                    ClientNetwork = _ => null,
                    Refuse = _ => throw new InvalidOperationException("an end-session from another site passes"),
                },
                new Microsoft.AspNetCore.Cors.Infrastructure.DefaultCorsPolicyProvider(
                    Microsoft.Extensions.Options.Options.Create(new Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions())),
                TestRefusalTally.New(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<BrowserRequestBarrierMiddleware>.Instance)
            .InvokeAsync(context);

        using var wide = new RateLimitWideLayer();
        var address = RateLimitAddress.Parse("203.0.113.7");
        string Key(TokenRequestClass requestClass) =>
            requestClass.Partition(7, address, wide, "token", () => new FixedWindowBudget(1, 60), () => new FixedWindowBudget(2, 60)).PartitionKey;

        Key(TokenRequestClass.Of(context)).Should().Be(Key(TokenRequestClass.ByAddress).Replace("v7:", $"v7:{partition}:", StringComparison.Ordinal),
            "the network's refreshes are never spent by a page that keeps sending browsers there (rows 475 and 478)");
        Key(TokenRequestClass.Of(new DefaultHttpContext())).Should().Be(Key(TokenRequestClass.ByAddress), "a request not counted apart counts as before");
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
