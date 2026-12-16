using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using API_Gateway.Configuration;
using API_Gateway.RateLimiting;
using Auth.Shared.RateLimiting;
using Auth_API.Tests.Authentication.OidcUserInfo;
using Auth_API.Tests.Configuration;
using Auth_API.Tests.Gateway;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.IdentityModel.Tokens;

namespace Auth_API.Tests.RateLimiting.Identity;

/// <summary>
/// OI-326 PR D, read from the API's built endpoints, the sources and the built parameters. T-D5: the
/// identity is read on the five endpoints the owner named and nowhere else: the gateway's list equals the
/// API's marked actions in both directions, routes to them, and reaches no other endpoint; and the cookie
/// has one reader. The parity of the two hosts' verification, with each other and with the platform scheme
/// but for the audience and the type.
/// </summary>
public sealed class RateLimitIdentityGuardTests(RateLimitPolicyCoverageTests.BuiltApiEndpoints api)
    : IClassFixture<RateLimitPolicyCoverageTests.BuiltApiEndpoints>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    #region T-D5: the five, and nowhere else

    [Fact]
    public void TheList_IsTheFiveEndpointsTheOwnerNamed()
    {
        RateLimitIdentity.Endpoints.Select(entry => Key(entry.Method!, entry.Template)).Should().BeEquivalentTo(
        [
            "GET /api/v{}/auth/account-bar",
            "GET /api/v{}/auth/end-session",
            "POST /api/v{}/auth/end-session",
            "POST /api/v{}/auth/logout/cookie",
            "POST /api/v{}/auth/refresh",
        ], "row 483: the account bar, sign-out at both methods, the refresh and the cookie sign-out; authorize waits for PR E");
    }

    [Fact]
    public void TheList_IsTheApisMarkedActions_InBothDirections()
    {
        var marked = Marked().Select(endpoint => endpoint.Key).ToHashSet();
        var listed = RateLimitIdentity.Endpoints.Select(entry => Key(entry.Method!, entry.Template)).ToHashSet();

        marked.Should().HaveCount(5, "the scan must reach the marked actions");
        marked.Except(listed).Should().BeEmpty("every action that reads the identity is listed for the gateway");
        listed.Except(marked).Should().BeEmpty("every listed endpoint is an action that reads it");
    }

    [Fact]
    public void EveryMarkedAction_IsAnonymous_AndCountsNoBearersPerson()
    {
        foreach (var (endpoint, _, _, _) in Marked())
        {
            endpoint.Metadata.GetMetadata<IAllowAnonymous>().Should().NotBeNull("{0}: the identity is read where no bearer reaches", endpoint.DisplayName);
            RateLimitSubject.CountsPerson(endpoint, Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme)
                .Should().BeFalse("{0} stays a network-counted endpoint for a bearer token (I1)", endpoint.DisplayName);
        }
    }

    /// <summary>Each listed path reaches, by the API's own routing, the action marked for it.</summary>
    [Fact]
    public async Task EachListedPath_RoutesToItsMarkedAction()
    {
        foreach (var entry in RateLimitIdentity.Endpoints)
        {
            var path = entry.Template.Replace("{version}", "1", StringComparison.Ordinal);
            var endpoint = await api.SelectAsync(entry.Method!, path);

            endpoint.Should().NotBeNull("{0} {1} reaches an endpoint", entry.Method, path);
            endpoint!.Metadata.GetMetadata<ReadsRateLimitIdentityAttribute>().Should().NotBeNull("{0} {1} reaches the action that reads the identity", entry.Method, path);
        }
    }

    /// <summary>No path of an endpoint that does not read the identity is matched by the list, at its own method.</summary>
    [Fact]
    public void NoOtherEndpoint_IsMatchedByTheList()
    {
        var others = api.Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<ReadsRateLimitIdentityAttribute>() is null)
            .ToList();
        others.Should().HaveCountGreaterThan(300, "the scan must reach the API's endpoints");

        var matched = others
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } declared ? declared : ["GET", "POST", "PUT", "PATCH", "DELETE"])
                .SelectMany(method => new[] { "x", "6f9619ff-8b86-d011-b42d-00c04fc964ff" }.Select(value => (Endpoint: endpoint, Method: method, Path: Sample(endpoint, value)))))
            .Where(sample => RateLimitIdentity.IsReadOn(Request(sample.Method, sample.Path)))
            .Select(sample => $"{sample.Method} {sample.Path} ({sample.Endpoint.DisplayName})")
            .ToList();

        matched.Should().BeEmpty("the list must reach no endpoint that does not read the identity: POST auth/login, authorize and resume among them");
    }

    [Theory]
    [InlineData("POST", "/api/v1/Auth/login")]
    [InlineData("GET", "/api/v1/Auth/authorize")]
    [InlineData("GET", "/api/v1/Auth/authorize/resume")]
    [InlineData("POST", "/api/v1/Auth/account-bar")]
    [InlineData("GET", "/api/v1/Auth/refresh")]
    [InlineData("POST", "/api/v1/Auth/end-session/server")]
    [InlineData("GET", "/api/v1/Auth/organization-setup")]
    [InlineData("POST", "/api/v1/Auth/delegation-consent")]
    // Review of #231 (R2-5): a listed path with a final newline is not that path.
    [InlineData("POST", "/api/v1/Auth/refresh\n")]
    [InlineData("GET", "/api/v1/Auth/account-bar/\n")]
    public void TheList_DoesNotReach(string method, string path)
    {
        RateLimitIdentity.IsReadOn(Request(method, path)).Should().BeFalse("{0} {1} does not read the identity", method, path);
    }

    /// <summary>
    /// The cookie has one reader, which each host asks only on the five: the gateway's middleware after the
    /// list, the API's after the marker. Its name is spelled once, and only its writer names it beside.
    /// </summary>
    [Fact]
    public void TheCookie_HasOneReader_AskedOnlyByTheTwoMiddlewares()
    {
        var sources = ProductionSources();

        Files(sources, "\"auth_rl\"").Should().BeEquivalentTo(["RateLimitIdentity.cs", "IdentityProviderSettings.cs"],
            "the name is a constant, spelled once, and copied once for the settings layer, which does not reference Auth.Shared and " +
            "reads no cookie: RateLimitIdentityCookieNameRuleTests holds the two equal (review of #231, R2-4)");
        Files(sources, "Cookies.TryGetValue(CookieName").Should().Equal(["RateLimitIdentity.cs"], "one read of the cookie");
        Files(sources, "RateLimitIdentity.CookieName").Should().Equal(["RateLimitIdentityCookie.cs"], "and its writer, which names it beside");
        Files(sources, "Cookies[RateLimitIdentity").Should().BeEmpty();
        Files(sources, "RateLimitIdentity.CookieOf(").Should().BeEquivalentTo(["GatewayCaller.cs", "RateLimitIdentityMiddleware.cs"],
            "one reader, asked by the two middlewares only");

        var gateway = Code(sources.Single(source => Path.GetFileName(source.Key) == "GatewayCaller.cs").Value);
        gateway.Should().MatchRegex(@"var readsIdentity = RateLimitIdentity\.IsReadOn\(request\);\s*var person = readsIdentity\s*\? await SubjectAsync\(RateLimitIdentity\.CookieOf\(request\), platform\.IdentityValidationParameters\)\s*: await BearersPersonAsync\(request, platform\);",
            "the gateway reads it after the list, and verifies it with the identity's parameters; elsewhere only a bearer");
        Regex.Matches(gateway, @"RateLimitIdentity\.CookieOf\(").Count.Should().Be(1, "one read, on the list's endpoints");
        Code(sources.Single(source => Path.GetFileName(source.Key) == "RateLimitIdentityMiddleware.cs").Value).Should().MatchRegex(
            @"GetMetadata<ReadsRateLimitIdentityAttribute>\(\) is not null\s*&& await _verifier\.PersonAsync\(RateLimitIdentity\.CookieOf\(context\.Request\)\)",
            "the API reads it after the marker");
    }

    /// <summary>The API decides the person before the limiter, after the barrier and the authentication, and once.</summary>
    [Fact]
    public void TheApisIdentityMiddleware_RunsOnce_AfterTheBarrier_BeforeTheLimiter()
    {
        var program = Code(Read("Auth_API", "Program.cs"));

        Regex.Matches(program, @"RateLimitIdentityMiddleware>").Count.Should().Be(1);
        program.Should().MatchRegex(@"app\.UseAuthentication\(\);\s*app\.UseMiddleware<RateLimitIdentityMiddleware>\(\);\s*app\.UseMiddleware<SignInAllowanceMiddleware>\(\);",
            "after authentication, ahead of the allowances and the limiter");
        program.IndexOf("app.UseApiBrowserRequestBarrier(", StringComparison.Ordinal)
            .Should().BePositive().And.BeLessThan(program.IndexOf("app.UseMiddleware<RateLimitIdentityMiddleware>();", StringComparison.Ordinal),
                "a request the barrier refuses costs no verification");
        program.IndexOf("app.UseRateLimiter();", StringComparison.Ordinal)
            .Should().BeGreaterThan(program.IndexOf("app.UseMiddleware<RateLimitIdentityMiddleware>();", StringComparison.Ordinal));
    }

    #endregion

    #region Parity of the two hosts

    /// <summary>
    /// The gateway verifies the identity with the parameters the API verifies it with, every setting the
    /// library reads but the key resolver (each end holds its own keys of the same set, resolved by the same
    /// rule: the kid, else every key); and both are the API's platform scheme's but for the audience and the
    /// type.
    /// </summary>
    [Fact]
    public void BothHosts_VerifyTheIdentity_WithTheSameParameters_ThePlatformSchemesButTheAudienceAndType()
    {
        using var tokens = new UserInfoTokens();
        var section = JsonNode.Parse(GatewayChannel.ApiAnswer(tokens.Settings, tokens.SigningKeys))!["platformTokens"];
        var gateway = GatewayPlatformTokens.Apply(section.Deserialize<GatewayPlatformTokensPayload>(Web), null, out _)!.IdentityValidationParameters;
        var apiIdentity = GatewayChannel.ApiIdentityVerifier(tokens.Settings, tokens.SigningKeys).Parameters;
        var platform = GatewayChannel.ApiPlatformScheme(tokens.Settings, tokens.SigningKeys).TokenValidationParameters;

        var settings = typeof(TokenValidationParameters).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property is { CanRead: true, CanWrite: true } && property.Name != nameof(TokenValidationParameters.IssuerSigningKeyResolver))
            .ToList();
        settings.Should().HaveCountGreaterThan(30, "the scan must reach the library's settings");
        foreach (var property in settings)
        {
            Same(property.GetValue(gateway), property.GetValue(apiIdentity)).Should().BeTrue("{0} is the same at both hosts", property.Name);
            if (property.Name is not (nameof(TokenValidationParameters.ValidAudience) or nameof(TokenValidationParameters.ValidTypes)))
            {
                Same(property.GetValue(apiIdentity), property.GetValue(platform)).Should().BeTrue("{0} is the platform scheme's", property.Name);
            }
        }

        apiIdentity.ValidAudience.Should().Be(RateLimitIdentity.Audience).And.NotBe(platform.ValidAudience);
        apiIdentity.ValidTypes.Should().Equal(RateLimitIdentity.TokenType);
        apiIdentity.ValidAlgorithms.Should().Equal("RS256");
        apiIdentity.ValidIssuer.Should().Be(platform.ValidIssuer, "the startup issuer");
        apiIdentity.ClockSkew.Should().Be(platform.ClockSkew);
        new[] { apiIdentity.ValidateIssuer, apiIdentity.ValidateAudience, apiIdentity.ValidateLifetime, apiIdentity.RequireExpirationTime, apiIdentity.RequireSignedTokens }
            .Should().AllSatisfy(check => check.Should().BeTrue());
        (apiIdentity.IssuerSigningKeyResolver is not null && gateway.IssuerSigningKeyResolver is not null).Should().BeTrue();
        new object?[] { gateway.IssuerSigningKey, gateway.AudienceValidator, gateway.LifetimeValidator, gateway.SignatureValidator, gateway.IssuerValidator, gateway.TypeValidator,
                apiIdentity.IssuerSigningKey, apiIdentity.AudienceValidator, apiIdentity.LifetimeValidator, apiIdentity.SignatureValidator, apiIdentity.IssuerValidator, apiIdentity.TypeValidator }
            .Should().AllSatisfy(member => member.Should().BeNull("no validator of its own: the library's, at both hosts"));
    }

    #endregion

    /// <summary>The API's endpoints that carry the marker, keyed as both lists spell them.</summary>
    private IEnumerable<(RouteEndpoint Endpoint, string Key, string Method, string Template)> Marked() =>
        api.Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<ReadsRateLimitIdentityAttribute>() is not null)
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["*"])
                .Select(method => (endpoint, Key(method, endpoint.RoutePattern.RawText!), method, endpoint.RoutePattern.RawText!)));

    /// <summary>An endpoint's method and template from the root, lowercase, each parameter as <c>{}</c> (NetworkCountedEndpointsGuardTests).</summary>
    private static string Key(string method, string template)
    {
        var path = "/" + template.Trim('/');
        path = Regex.Replace(path, @"\{[^}:]+:apiVersion\}", "{}");
        path = Regex.Replace(path, @"\{[^}:]+:([^}]+)\}", "{:$1}");
        path = Regex.Replace(path, @"\{[^}:]+\}", "{}");
        return $"{method.ToUpperInvariant()} {path.ToLowerInvariant()}";
    }

    /// <summary>A path the endpoint's template spells: the version as 1, every other parameter as <paramref name="value"/>.</summary>
    private static string Sample(RouteEndpoint endpoint, string value)
    {
        var path = "/" + endpoint.RoutePattern.RawText!.Trim('/');
        path = Regex.Replace(path, @"\{[^}:]+:apiVersion\}", "1");
        return Regex.Replace(path, @"\{[^}]+\}", value);
    }

    private static HttpRequest Request(string method, string path) =>
        new DefaultHttpContext { Request = { Method = method, Path = path } }.Request;

    private static bool Same(object? first, object? second) => (first, second) switch
    {
        (null, null) => true,
        (Delegate, _) or (_, Delegate) => false,
        (string a, string b) => a == b,
        (System.Collections.IDictionary a, System.Collections.IDictionary b) =>
            a.Count == b.Count && a.Keys.Cast<object>().All(key => b.Contains(key) && Equals(a[key], b[key])),
        (System.Collections.IEnumerable a, System.Collections.IEnumerable b) => a.Cast<object?>().SequenceEqual(b.Cast<object?>()),
        _ => Equals(first, second),
    };

    /// <summary>The C# sources of the hosts, the shared library and the layers below, by path.</summary>
    private static Dictionary<string, string> ProductionSources()
    {
        var root = ApiSourceScan.SolutionDirectory();
        var separator = Path.DirectorySeparatorChar;
        var files = new[] { "Auth_API", "API_Gateway", "Auth.Shared", "Auth.Application", "Auth.Infrastructure", "Auth.Domain" }
            .SelectMany(project => Directory.GetFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !file.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .ToList();
        files.Should().HaveCountGreaterThan(500, "the scan must reach every production project");
        return files.ToDictionary(file => file, file => File.ReadAllText(file).Replace("\r\n", "\n"));
    }

    /// <summary>The names of the files whose code (comments left out) contains <paramref name="text"/>.</summary>
    private static List<string> Files(Dictionary<string, string> sources, string text) =>
        sources.Where(source => Code(source.Value).Contains(text, StringComparison.Ordinal))
            .Select(source => Path.GetFileName(source.Key))
            .ToList();

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), Path.Combine(parts))).Replace("\r\n", "\n");

    private static string Code(string source) =>
        string.Join('\n', source.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)
            && !line.TrimStart().StartsWith("///", StringComparison.Ordinal)));
}
