using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using API_Gateway.Configuration;
using Auth_API.Common.Authentication;
using Auth_API.Modules.Internal.Controllers;
using Auth_API.Tests.Authentication.OidcUserInfo;
using Auth_API.Tests.Infrastructure;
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
        var api = AccessTokenValidation.Platform(tokens.Settings, tokens.SigningKeys);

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
        (gateway.ValidTypes ?? []).Should().BeEquivalentTo(api.ValidTypes ?? []).And.BeEmpty("the platform scheme checks no typ");
        gateway.TryAllIssuerSigningKeys.Should().Be(api.TryAllIssuerSigningKeys);
        (gateway.IssuerSigningKeyResolver is not null).Should().Be(api.IssuerSigningKeyResolver is not null).And.BeTrue();
        new object?[] { gateway.IssuerSigningKey, gateway.AudienceValidator, gateway.LifetimeValidator, gateway.SignatureValidator, gateway.IssuerValidator }
            .Should().AllSatisfy(member => member.Should().BeNull("no validator of its own: the library's, as at the API"));
        new object?[] { api.AudienceValidator, api.LifetimeValidator, api.SignatureValidator, api.IssuerValidator }
            .Should().AllSatisfy(member => member.Should().BeNull());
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
