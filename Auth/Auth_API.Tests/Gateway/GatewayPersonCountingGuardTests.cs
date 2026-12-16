using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using API_Gateway.Configuration;
using API_Gateway.RateLimiting;
using Auth_API.Common.Authentication;
using Auth_API.Modules.Internal.Controllers;
using Auth_API.Tests.Authentication.OidcUserInfo;
using Auth_API.Tests.Infrastructure;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// OI-326 PR C, read from the sources and the types, since no test runs the gateway's Program.cs:
/// where the caller middleware runs (T-G9), that the gateway verifies with the API's platform
/// parameters, that the channel's platform section has one shape at both ends, and the packages.
/// </summary>
public sealed class GatewayPersonCountingGuardTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>T-G9: once, right after the barrier, before the assertion marking and the limiter.</summary>
    [Fact]
    public void TheCallerMiddleware_RunsOnce_RightAfterTheBarrier_BeforeTheAssertionMarkingAndTheLimiter()
    {
        var program = CodeOnly(ReadSource("API_Gateway", "Program.cs"));

        Regex.Matches(program, @"GatewayCallerMiddleware>").Count.Should().Be(1, "the caller is decided once");
        var barrier = program.IndexOf("app.UseBrowserRequestBarrier(", StringComparison.Ordinal);
        var barrierEnd = program.IndexOf("});", barrier, StringComparison.Ordinal) + "});".Length;
        var caller = program.IndexOf("app.UseMiddleware<GatewayCallerMiddleware>();", StringComparison.Ordinal);
        var assertion = program.IndexOf("app.UseMiddleware<ClientAssertionPresenceMiddleware>(", StringComparison.Ordinal);
        var limiter = program.IndexOf("app.UseRateLimiter();", StringComparison.Ordinal);

        barrier.Should().BePositive();
        caller.Should().BeGreaterThan(barrierEnd, "a request the barrier refuses costs no verification");
        program[barrierEnd..caller].Trim().Should().BeEmpty("nothing runs between the barrier and the caller middleware");
        assertion.Should().BeGreaterThan(caller);
        limiter.Should().BeGreaterThan(assertion, "the limiter's partitioners read what the middleware marked");
    }

    [Fact]
    public void TheGateway_VerifiesWithTheApisPlatformParameters()
    {
        using var tokens = new UserInfoTokens();
        var section = JsonNode.Parse(GatewayChannel.ApiAnswer(tokens.Settings, tokens.SigningKeys))!["platformTokens"];
        var gateway = GatewayPlatformTokens.Apply(section.Deserialize<GatewayPlatformTokensPayload>(Web), null, out var rejection)!.ValidationParameters;

        // The API's platform scheme as its registration builds it (review round 1, R2-9): its options,
        // its handler with them.
        var scheme = GatewayChannel.ApiPlatformScheme(tokens.Settings, tokens.SigningKeys);
        var api = scheme.TokenValidationParameters;
        var handler = GatewayCallerMiddleware.NewTokenHandler();
        scheme.UseSecurityTokenValidators.Should().BeFalse("the API validates with its token handlers");
        var apiHandler = scheme.TokenHandlers.Should().ContainSingle().Which.Should().BeOfType<JsonWebTokenHandler>().Subject;
        handler.MapInboundClaims.Should().Be(scheme.MapInboundClaims).And.Be(apiHandler.MapInboundClaims).And.BeFalse("claims keep their JWT names, sub among them");
        handler.MaximumTokenSizeInBytes.Should().Be(apiHandler.MaximumTokenSizeInBytes);

        rejection.Should().BeNull();

        // Every public setting the library reads (F7 review, nit 6), but the key resolver: each end holds
        // its own keys, from the same set, and the resolution rule (the kid, else every key) is T-G1's.
        var settings = typeof(TokenValidationParameters).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property is { CanRead: true, CanWrite: true }
                && property.Name != nameof(TokenValidationParameters.IssuerSigningKeyResolver))
            .ToList();
        settings.Should().HaveCountGreaterThan(30, "the scan must reach the library's settings");
        foreach (var property in settings)
        {
            Same(property.GetValue(gateway), property.GetValue(api)).Should().BeTrue(
                "{0} is the API's platform scheme's, and no validator of its own replaces the library's", property.Name);
        }

        gateway.ValidateIssuer.Should().Be(api.ValidateIssuer).And.BeTrue();
        gateway.ValidIssuer.Should().Be(api.ValidIssuer);
        gateway.ValidateAudience.Should().Be(api.ValidateAudience).And.BeTrue();
        gateway.ValidAudience.Should().Be(api.ValidAudience);
        gateway.ValidateLifetime.Should().Be(api.ValidateLifetime).And.BeTrue();
        gateway.ClockSkew.Should().Be(api.ClockSkew);
        gateway.RequireExpirationTime.Should().Be(api.RequireExpirationTime).And.BeTrue();
        gateway.RequireSignedTokens.Should().Be(api.RequireSignedTokens).And.BeTrue();
        gateway.ValidateIssuerSigningKey.Should().Be(api.ValidateIssuerSigningKey);
        gateway.ValidAlgorithms.Should().Equal(api.ValidAlgorithms).And.Equal("RS256");
        gateway.ValidTypes.Should().Equal(api.ValidTypes).And.Equal(AccessTokenValidation.AppAccessTokenTypes,
            "both ends take an access token's type and no other, so no other token the platform signs counts as one (review of #231, R2-2)");
        gateway.TryAllIssuerSigningKeys.Should().Be(api.TryAllIssuerSigningKeys);
        (gateway.IssuerSigningKeyResolver is not null).Should().Be(api.IssuerSigningKeyResolver is not null).And.BeTrue();
        new object?[] { gateway.IssuerSigningKey, gateway.AudienceValidator, gateway.LifetimeValidator, gateway.SignatureValidator, gateway.IssuerValidator }
            .Should().AllSatisfy(member => member.Should().BeNull("no validator of its own: the library's, as at the API"));
        new object?[] { api.AudienceValidator, api.LifetimeValidator, api.SignatureValidator, api.IssuerValidator }
            .Should().AllSatisfy(member => member.Should().BeNull());
    }

    /// <summary>
    /// Review round 1 (R2-4): a bucket that counts nothing is one of three branches and no other: the
    /// global bucket's for a token request carrying an assertion (OI-178), and auth's and api's Q4.
    /// </summary>
    [Fact]
    public void EveryBranchThatCountsNothing_IsOneOfTheThreeAllowed()
    {
        var program = CodeOnly(ReadSource("API_Gateway", "Program.cs"));
        var start = program.IndexOf("builder.Services.AddRateLimiter(", StringComparison.Ordinal);
        // With the builders Program.cs calls for the buckets that may count a person (review of #231, R2-7).
        var limiter = program[start..program.IndexOf("options.OnRejected", start, StringComparison.Ordinal)] + "\n" + GatewayLimiterSource.Partitions;
        string[] allowed =
        [
            @"if \(ClientAssertionPresenceMiddleware\.IsMarked\(context\)\)\s*\{\s*return RateLimitPartition\.GetNoLimiter\(""token-assertion""\);\s*\}",
            @"if \(caller\.LeavesAuthToTheGlobalBucket\(context\.Request\)\)\s*\{\s*return RateLimitPartition\.GetNoLimiter\(""auth""\);\s*\}",
            @"if \(caller\.LeftToTheGlobalBucket\)\s*\{\s*return RateLimitPartition\.GetNoLimiter\(""api""\);\s*\}",
        ];

        Regex.Matches(limiter, @"GetNoLimiter\(").Count.Should().Be(allowed.Length, "a bucket that counts nothing is one of the allowed branches");
        foreach (var branch in allowed)
        {
            Regex.Matches(limiter, branch).Count.Should().Be(1, "the branch {0} is there once", branch);
        }

        limiter.Should().NotContain("RateLimitPartition.Get(", "no partition of its own escapes the limiters these guards read");
    }

    /// <summary>
    /// Review round 2 (R2-3): the gateway registers the clock its settings poller ages the API's keys by.
    /// No test builds the gateway's services, so a missing registration would show only when it starts.
    /// </summary>
    [Fact]
    public void TheGateway_RegistersTheClockItsSettingsPollerReads()
    {
        CodeOnly(ReadSource("API_Gateway", "Program.cs")).Should().Contain("builder.Services.TryAddSingleton(TimeProvider.System);");
    }

    /// <summary>Review round 1 (R2-10): the token handler is the middleware's own, never a static field (P4).</summary>
    [Fact]
    public void TheTokenHandler_IsAnInstanceField_NeverAStaticOne()
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic;
        typeof(GatewayCallerMiddleware).GetFields(all | BindingFlags.Static)
            .Should().NotContain(field => typeof(JsonWebTokenHandler).IsAssignableFrom(field.FieldType), "no static mutable state");
        typeof(GatewayCallerMiddleware).GetFields(all | BindingFlags.Instance)
            .Should().ContainSingle(field => field.FieldType == typeof(JsonWebTokenHandler) && field.IsInitOnly);
    }

    [Fact]
    public void TheChannelsPlatformSection_HasOneShapeAtBothEnds_AppendedLast()
    {
        Members(typeof(GatewayPlatformTokensPayload)).Should().Equal(Members(typeof(GatewayPlatformTokensResponse)));
        Members(typeof(GatewayVerificationKeyPayload)).Should().Equal(Members(typeof(GatewayVerificationKeyResponse)));
        Members(typeof(GatewayRuntimeSettingsResponse)).Last().Should().Be("PlatformTokens", "appended: an older gateway ignores it");

        var wire = typeof(GatewayRuntimeSettingsPoller).GetNestedType("GatewayRuntimeSettingsPayload", BindingFlags.NonPublic);
        wire.Should().NotBeNull("the poller reads the pull into its own wire record");
        Members(wire!).Should().Equal(Members(typeof(GatewayRuntimeSettingsResponse)));
        wire!.GetProperty("PlatformTokens")!.PropertyType.Should().Be(typeof(GatewayPlatformTokensPayload));
    }

    [Fact]
    public void TheGateway_UsesTheSolutionsIdentityModel_WithTheSameBclCryptographyPin()
    {
        var gateway = Packages("API_Gateway", "API_Gateway.csproj");
        var application = Packages("Auth.Application", "Auth.Application.csproj");

        gateway.Keys.Where(name => name.Contains("IdentityModel", StringComparison.Ordinal))
            .Should().Equal(["Microsoft.IdentityModel.JsonWebTokens"], "the one package token verification needs");
        gateway["Microsoft.IdentityModel.JsonWebTokens"].Should().Be(application["Microsoft.IdentityModel.Tokens"], "the solution's version");
        gateway["Microsoft.Bcl.Cryptography"].Should().Be(application["Microsoft.Bcl.Cryptography"],
            "this graph is restored and audited on its own: without the pin it resolves the vulnerable version");
    }

    /// <summary>Whether two settings are the same: equal values, equal sequences, or both absent. Two validators never are.</summary>
    private static bool Same(object? gateway, object? api) => (gateway, api) switch
    {
        (null, null) => true,
        (Delegate, _) or (_, Delegate) => false,
        (string a, string b) => a == b,
        (System.Collections.IDictionary a, System.Collections.IDictionary b) =>
            a.Count == b.Count && a.Keys.Cast<object>().All(key => b.Contains(key) && Equals(a[key], b[key])),
        (System.Collections.IEnumerable a, System.Collections.IEnumerable b) => a.Cast<object?>().SequenceEqual(b.Cast<object?>()),
        _ => Equals(gateway, api),
    };

    private static IReadOnlyList<string> Members(Type record) =>
        record.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .OrderByDescending(constructor => constructor.GetParameters().Length)
            .First()
            .GetParameters()
            .Select(parameter => parameter.Name!)
            .ToList();

    private static Dictionary<string, string> Packages(params string[] path) =>
        XDocument.Parse(ReadSource(path))
            .Descendants("PackageReference")
            .ToDictionary(reference => (string)reference.Attribute("Include")!, reference => (string)reference.Attribute("Version")!);

    private static string ReadSource(params string[] relativeParts) =>
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), Path.Combine(relativeParts))).Replace("\r\n", "\n");

    private static string CodeOnly(string source) =>
        string.Join('\n', source.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
}
