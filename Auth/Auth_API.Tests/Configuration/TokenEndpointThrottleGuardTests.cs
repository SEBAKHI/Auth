using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Application.SystemSettings;
using Auth_API.Modules.Authentication.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// The OAuth token endpoint and token revocation have a budget of their own (OI-171).
/// </summary>
/// <remarks>
/// Both used to be counted in the sign-in bucket: twenty a minute per client address, at
/// the API ("login") and at the edge ("auth", through the /auth/ catch-all). A server-side
/// web application (a Backend-for-Frontend) or a fleet of machine clients behind one address
/// sends every user's code exchange and every refresh from that one address, so about three
/// hundred people signed in through one server with 15-minute access tokens already spent
/// the whole allowance, and the people beyond that were refused and signed out. Raising the
/// sign-in limit to serve them would have loosened the password throttle for everyone.
///
/// <para>
/// Nothing at these two endpoints can be guessed: authorization codes and refresh tokens are
/// 256-bit values and a client assertion is a signature. So a high per-address budget costs
/// no brute-force resistance there, while the sign-in bucket keeps its twenty.
/// </para>
///
/// <para>
/// Asserted against source and configuration text, the way the other throttle splits are
/// (<see cref="SignInPageThrottleGuardTests"/>, <see cref="RegistrationThrottleGuardTests"/>):
/// the gateway is a separate process this project holds no reference to, and the API's
/// policies are registered inline in its Program.cs. What a client meets at the API (the
/// refusal at the token limit, the two buckets apart, revocation on the token budget) is
/// proven on a running host by <see cref="Authentication.TokenEndpointBudgetTests"/>.
/// </para>
/// </remarks>
public class TokenEndpointThrottleGuardTests
{
    private const string PolicyName = "token";
    private const string CatchAllPath = "/api/v{version:int}/auth/{**catch-all}";

    #region The API half

    [Theory]
    [InlineData(" Token([FromForm] OAuthTokenRequest request")]
    [InlineData(" RevokeToken([FromForm] RevokeTokenRequest request")]
    [InlineData(" EndSessionFromServer([FromForm] ServerSignOutRequest request")]
    // OI-326 B2: the session endpoints, by a 256-bit token or the sign-on cookie.
    [InlineData("public async Task<IActionResult> RefreshToken(")]
    [InlineData("public async Task<IActionResult> EndSession(")]
    [InlineData("public async Task<IActionResult> LogoutWithRefreshCookie(")]
    // OI-326 PR D: the sign-out confirmation, which spent a sign-in failure on every sign-out.
    [InlineData("public async Task<IActionResult> ConfirmEndSession(")]
    public void TheTokenRevokeAndSessionActions_OptIntoTheTokenPolicy_NotTheSignInOne(string signature)
    {
        var attributes = AttributeBlockAbove(
            ReadSource("Auth_API", "Modules", "Authentication", "Controllers", "AuthController.cs"), signature);

        attributes.Should().Contain($"[EnableRateLimiting(\"{PolicyName}\")]",
            "{0} is spent by a server renewing its users' tokens, and nothing at it can be guessed", signature);
        attributes.Should().NotContain("[EnableRateLimiting(\"login\")]",
            "{0} sharing the sign-in allowance is the defect these tests exist for", signature);
        attributes.Should().NotContain("[DisableRateLimiting",
            "{0} is anonymous: with the limiter switched off, one address decides how much of it this process does", signature);
    }

    [Fact]
    public void TheTokenPolicy_IsTheOnlyPolicyTheseSevenActionsSpend()
    {
        // Exactly these actions: another endpoint on this budget would be spending an allowance
        // sized for renewals, and an endpoint that checks a password must never be. The third,
        // the server-side sign-out (OI-183), is revocation's sibling: one call per sign-out from
        // the same server, checking a signature and a 256-bit token, never a password. The next
        // three (OI-326 B2) manage a session by a 256-bit token or the sign-on cookie and create
        // nothing: the refresh token's own endpoint, and the two browser sign-outs. The seventh
        // (OI-326 PR D) is the sign-out confirmation, which ends a session by the sign-on cookie.
        // The whole project, not only Modules: a controller or an endpoint mapped anywhere
        // under Auth_API could name the policy. Build output is skipped.
        var apiRoot = Path.Combine(SolutionDirectory(), "Auth_API");
        var sources = Directory
            .GetFiles(apiRoot, "*.cs", SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(apiRoot, file)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(segment => segment is "bin" or "obj"))
            .ToDictionary(file => file, File.ReadAllText);
        sources.Keys.Should().Contain(file => Path.GetFileName(file) == "Program.cs");

        var spenders = sources
            .SelectMany(source => Regex.Matches(source.Value, $"\\[EnableRateLimiting\\(\"{PolicyName}\"\\)\\]")
                .Select(_ => Path.GetFileName(source.Key)))
            .ToList();

        spenders.Should().Equal(Enumerable.Repeat("AuthController.cs", 7),
            "the token budget belongs to POST auth/token, POST auth/end-session/server, POST auth/revoke, "
            + "POST auth/refresh, GET and POST auth/end-session and POST auth/logout/cookie, and nothing else");
        sources.Where(source => source.Value.Contains($"RequireRateLimiting(\"{PolicyName}\")", StringComparison.Ordinal))
            .Select(source => Path.GetFileName(source.Key))
            .Should().BeEmpty("an endpoint mapped in code could spend the token budget without an attribute");

        // On either action or on the controller, [DisableRateLimiting] wins over the policy:
        // both endpoints would be anonymous and unlimited at the API, whatever the attribute says.
        ReadSource("Auth_API", "Modules", "Authentication", "Controllers", "AuthController.cs")
            .Should().NotContain("DisableRateLimiting",
                "the token and revocation endpoints are anonymous, and the token budget is all that bounds them here");
    }

    [Fact]
    public void TheApiPolicy_ReadsItsOwnPair_AndIsStampedWithTheSettingsVersion()
    {
        var body = PolicyBody(ReadSource("Auth_API", "Program.cs"), PolicyName);

        body.Should().Contain("GetValue(\"RateLimiting:TokenPermitLimit\", 300)");
        body.Should().Contain("GetValue(\"RateLimiting:TokenWindowSeconds\", 60)");
        body.Should().NotContain("Login", "the token budget must not read the sign-in pair");
        body.Should().Contain("settingsVersion()",
            "a saved limit reaches new partitions only through the settings-version stamp");
        body.Should().Contain("httpContext.ResolveCountedClientAddress().Address",
            "per client address, like the sign-in policy, or one caller would spend everyone's budget");
    }

    /// <summary>
    /// The split must not move the sign-in bucket itself (S3 of the task): password sign-in
    /// from one address is still refused at the twenty-first attempt in a minute.
    /// </summary>
    [Fact]
    public void TheSignInPolicy_KeepsItsPairAndItsDefaults()
    {
        var body = PolicyBody(ReadSource("Auth_API", "Program.cs"), "login");

        body.Should().Contain("GetValue(\"RateLimiting:LoginPermitLimit\", 20)");
        body.Should().Contain("GetValue(\"RateLimiting:LoginWindowSeconds\", 60)");
        body.Should().NotContain("Token");

        var section = SystemSettingsRegistry.TryGet("RateLimiting")!;
        Convert.ToInt64(SystemSettingsRegistry.TryGetField(section, "LoginPermitLimit")!.DefaultValue).Should().Be(20);
        Convert.ToInt64(SystemSettingsRegistry.TryGetField(section, "LoginWindowSeconds")!.DefaultValue).Should().Be(60);

        var gateway = SystemSettingsRegistry.TryGet("GatewayRateLimiting")!;
        Convert.ToInt64(SystemSettingsRegistry.TryGetField(gateway, "AuthPermitLimit")!.DefaultValue).Should().Be(20);
        Convert.ToInt64(SystemSettingsRegistry.TryGetField(gateway, "AuthWindowSeconds")!.DefaultValue).Should().Be(60);
    }

    [Theory]
    [InlineData("RateLimiting")]
    [InlineData("GatewayRateLimiting")]
    public void BothSections_OfferThePair_WithTheSizedDefaults(string sectionKey)
    {
        var section = SystemSettingsRegistry.TryGet(sectionKey);
        section.Should().NotBeNull();

        var permit = SystemSettingsRegistry.TryGetField(section!, "TokenPermitLimit");
        var window = SystemSettingsRegistry.TryGetField(section!, "TokenWindowSeconds");

        permit.Should().NotBeNull("a limit that cannot be raised from the console cannot be raised when a relying party grows");
        window.Should().NotBeNull();
        Convert.ToInt64(permit!.DefaultValue).Should().Be(300);
        Convert.ToInt64(window!.DefaultValue).Should().Be(60);
        permit.Editable.Should().BeTrue();
        window.Editable.Should().BeTrue();
    }

    #endregion

    #region The gateway half

    [Fact]
    public void TheGatewayPolicy_ReadsItsOwnPair_AndIsStampedWithTheSettingsVersion()
    {
        // Built by GatewayPartitions.Token from the request's own settings version and network (review of #231, R2-7).
        PolicyBody(ReadSource("API_Gateway", "Program.cs"), PolicyName).Should().MatchRegex(
            Gateway.GatewayLimiterSource.Wiring($"options.AddPolicy(\"{PolicyName}\", context =>", "Token"));
        var body = Gateway.GatewayLimiterSource.Builder("Token");

        body.Should().Contain("limits.TokenPermitLimit");
        body.Should().Contain("limits.TokenWindowSeconds");
        body.Should().NotContain("limits.Auth", "the token budget must not read the sign-in pair");
        body.Should().Contain("Prefix(settingsVersion, context)");
        Gateway.GatewayLimiterSource.Partitions.Should().Contain(Gateway.GatewayLimiterSource.PrefixHelper, "stamped with the settings version");
    }

    [Theory]
    [InlineData("token-route", "/api/v{version:int}/auth/token", null)]
    [InlineData("revoke-route", "/api/v{version:int}/auth/revoke", null)]
    [InlineData("end-session-server-route", "/api/v{version:int}/auth/end-session/server", null)]
    // OI-326 PR C: the three the API counts on its token policy since B2, which the gateway carried on
    // auth-route until now. GET end-session only: POST end-session, on the same path, stays on auth-route.
    [InlineData("refresh-route", "/api/v{version:int}/auth/refresh", null)]
    [InlineData("end-session-route", "/api/v{version:int}/auth/end-session", "GET")]
    [InlineData("logout-cookie-route", "/api/v{version:int}/auth/logout/cookie", null)]
    public void TheGateway_CarvesEachPathOutOfTheAuthCatchAll_OntoTheTokenPolicy(string routeName, string path, string? method)
    {
        var routes = GatewayRoutes();

        var route = routes.SingleOrDefault(r => r.Name == routeName);
        route.Should().NotBeNull("the edge must forward {0} on a route of its own", path);
        route!.Path.Should().Be(path, "an exact path, so nothing else under /auth/ rides on it");
        route.Cluster.Should().Be("auth-cluster");
        route.Policy.Should().Be(PolicyName);
        route.Order.Should().Be(-1);
        route.Methods.Should().Equal(method is null ? [] : [method], "{0} carries {1}", routeName, method ?? "every method");
        routes.Where(r => r.Path == path).Should().ContainSingle();

        var catchAll = routes.Single(r => r.Path == CatchAllPath);
        catchAll.Policy.Should().Be("auth", "sign-in stays on the sign-in limit");
        route.Order.Should().BeLessThan(catchAll.Order,
            "a literal segment already outranks a catch-all, but the budget a relying party depends on "
            + "should not rest on that being remembered by whoever edits these routes next");
    }

    /// <summary>
    /// Carving the token routes changes which route serves exactly their endpoints, and no other
    /// (S1 of the task; S2 of OI-183; OI-326 PR C). Every endpoint the API's controllers expose under
    /// /auth/ is resolved, by its method and path, against the gateway's routes twice — with the
    /// carved routes and without them — and the winners compared. POST end-session, beside the GET
    /// that moves, stays on auth-route.
    /// </summary>
    /// <remarks>
    /// The resolution mirrors ASP.NET Core endpoint selection as YARP uses it: the lowest
    /// Order wins, then the more specific template (a literal path over a catch-all, a longer
    /// catch-all prefix over a shorter one).
    /// </remarks>
    [Fact]
    public void CarvingTheTokenRoutes_MovesOnlyTheTokenPolicysEndpoints()
    {
        var carved = new[] { "token-route", "revoke-route", "end-session-server-route", "refresh-route", "end-session-route", "logout-cookie-route" };
        var withTokenRoutes = GatewayRoutes();
        var before = withTokenRoutes.Where(r => !carved.Contains(r.Name)).ToList();
        before.Count.Should().Be(withTokenRoutes.Count - carved.Length);

        var endpoints = AuthApiEndpointsUnderAuth();
        endpoints.Should().HaveCountGreaterThan(30, "AuthController and TwoFactorController expose dozens of /auth/ routes");
        endpoints.Should().Contain([("POST", "/api/v1/auth/token"), ("POST", "/api/v1/auth/revoke"), ("POST", "/api/v1/auth/login"),
            ("GET", "/api/v1/auth/end-session"), ("POST", "/api/v1/auth/end-session"), ("POST", "/api/v1/auth/end-session/server")]);

        var moved = endpoints
            .Select(endpoint => (endpoint.Method, endpoint.Path,
                Before: Resolve(before, endpoint.Method, endpoint.Path)?.Name, After: Resolve(withTokenRoutes, endpoint.Method, endpoint.Path)?.Name))
            .Where(result => result.Before != result.After)
            .ToList();

        moved.Should().BeEquivalentTo(
        [
            (Method: "POST", Path: "/api/v1/auth/token", Before: (string?)"auth-route", After: (string?)"token-route"),
            (Method: "POST", Path: "/api/v1/auth/revoke", Before: (string?)"auth-route", After: (string?)"revoke-route"),
            (Method: "POST", Path: "/api/v1/auth/end-session/server", Before: (string?)"auth-route", After: (string?)"end-session-server-route"),
            (Method: "POST", Path: "/api/v1/auth/refresh", Before: (string?)"auth-route", After: (string?)"refresh-route"),
            (Method: "GET", Path: "/api/v1/auth/end-session", Before: (string?)"auth-route", After: (string?)"end-session-route"),
            (Method: "POST", Path: "/api/v1/auth/logout/cookie", Before: (string?)"auth-route", After: (string?)"logout-cookie-route"),
        ]);
    }

    [Fact]
    public void TheEdgeSeed_EqualsTheRegistryDefaults_ForTheTokenPair()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(SolutionDirectory(), "API_Gateway", "appsettings.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

        var seed = document.RootElement.GetProperty("RateLimiting");
        seed.GetProperty("TokenPermitLimit").GetInt32().Should().Be(300);
        seed.GetProperty("TokenWindowSeconds").GetInt32().Should().Be(60);
    }

    #endregion

    #region Helpers

    private sealed record GatewayRoute(string Name, string Path, string? Cluster, string? Policy, int Order, IReadOnlyList<string> Methods);

    private static GatewayRoute? Resolve(IEnumerable<GatewayRoute> routes, string method, string path) => routes
        .Where(route => Matches(route.Path, path)
            && (route.Methods.Count == 0 || route.Methods.Contains(method, StringComparer.OrdinalIgnoreCase)))
        .OrderBy(route => route.Order)
        .ThenBy(route => route.Path.Contains("{**", StringComparison.Ordinal) ? 1 : 0)
        .ThenByDescending(route => route.Path.Length)
        .FirstOrDefault();

    private static bool Matches(string template, string path)
    {
        var concrete = template.Replace("{version:int}", "1", StringComparison.Ordinal);
        var catchAll = concrete.IndexOf("{**", StringComparison.Ordinal);

        return catchAll < 0
            ? string.Equals(concrete, path, StringComparison.OrdinalIgnoreCase)
            : path.StartsWith(concrete[..catchAll], StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Every action the API serves under /api/v1/auth/: its method and its path, parameters filled in.</summary>
    private static List<(string Method, string Path)> AuthApiEndpointsUnderAuth()
    {
        var controllers = typeof(AuthController).Assembly.GetTypes()
            .Where(type => type.IsClass && !type.IsAbstract && typeof(ControllerBase).IsAssignableFrom(type));

        var endpoints = new List<(string Method, string Path)>();
        foreach (var controller in controllers)
        {
            var name = controller.Name.EndsWith("Controller", StringComparison.Ordinal)
                ? controller.Name[..^"Controller".Length]
                : controller.Name;

            foreach (var prefix in controller.GetCustomAttributes<RouteAttribute>(inherit: true).Select(r => r.Template))
            {
                foreach (var method in controller.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    foreach (var verb in method.GetCustomAttributes<HttpMethodAttribute>(inherit: true))
                    {
                        var template = string.IsNullOrEmpty(verb.Template) ? prefix : $"{prefix}/{verb.Template}";
                        var path = "/" + Regex.Replace(
                            template
                                .Replace("{version:apiVersion}", "1", StringComparison.OrdinalIgnoreCase)
                                .Replace("[controller]", name, StringComparison.OrdinalIgnoreCase),
                            @"\{[^}]+\}", "x").Trim('/');

                        if (path.StartsWith("/api/v1/auth/", StringComparison.OrdinalIgnoreCase))
                        {
                            endpoints.AddRange(verb.HttpMethods.Select(httpMethod => (httpMethod, path.ToLowerInvariant())));
                        }
                    }
                }
            }
        }

        return endpoints.Distinct().ToList();
    }

    private static List<GatewayRoute> GatewayRoutes()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(SolutionDirectory(), "API_Gateway", "appsettings.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

        var routes = document.RootElement
            .GetProperty("ReverseProxy")
            .GetProperty("Routes")
            .EnumerateObject()
            .Select(route => new GatewayRoute(
                route.Name,
                route.Value.GetProperty("Match").GetProperty("Path").GetString() ?? string.Empty,
                route.Value.TryGetProperty("ClusterId", out var cluster) ? cluster.GetString() : null,
                route.Value.TryGetProperty("RateLimiterPolicy", out var policy) ? policy.GetString() : null,
                route.Value.TryGetProperty("Order", out var order) ? order.GetInt32() : 0,
                route.Value.GetProperty("Match").TryGetProperty("Methods", out var methods)
                    ? methods.EnumerateArray().Select(m => m.GetString()!).ToList()
                    : []))
            .ToList();

        routes.Should().NotBeEmpty("the gateway must define ReverseProxy routes");
        return routes;
    }

    /// <summary>
    /// The registration statement of one named policy: from <c>options.AddPolicy</c> to the
    /// end of its <c>QueueLimit</c> line, the last option every fixed-window policy here sets,
    /// so the comment above the NEXT policy is never read as this one's.
    /// </summary>
    private static string PolicyBody(string program, string policy)
    {
        var start = program.IndexOf($"options.AddPolicy(\"{policy}\"", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the {0} policy must be registered", policy);

        // To the end of its first limiter's options, or to the next policy when it builds its
        // limiters elsewhere (the API's token policy, OI-178): never into the next policy's body.
        var next = program.IndexOf("options.AddPolicy(", start + 1, StringComparison.Ordinal);
        var queueLimit = program.IndexOf("QueueLimit = ", start, StringComparison.Ordinal);
        var end = queueLimit > start && (next < 0 || queueLimit < next) ? program.IndexOf('\n', queueLimit) : next;
        end.Should().BeGreaterThan(start, "the {0} policy must end somewhere", policy);
        return program[start..end];
    }

    private static string AttributeBlockAbove(string source, string signature)
    {
        var index = source.IndexOf(signature, StringComparison.Ordinal);
        index.Should().BeGreaterThan(0, "{0} must exist in the controller", signature);

        var block = source[Math.Max(0, index - 800)..index];
        block = block[(block.LastIndexOf("</summary>", StringComparison.Ordinal) + 1)..];

        // Code lines only: a commented-out attribute must not satisfy the check.
        return string.Join('\n', block.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
    }

    private static string ReadSource(params string[] relativeParts)
        => File.ReadAllText(Path.Combine(SolutionDirectory(), Path.Combine(relativeParts)));

    private static string SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Auth.sln")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the tests must be able to find Auth.sln above their output folder");
        return directory!.FullName;
    }

    #endregion
}
