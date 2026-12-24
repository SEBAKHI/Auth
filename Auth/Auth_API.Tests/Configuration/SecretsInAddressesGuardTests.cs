using System.Text.RegularExpressions;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Routing;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// OI-330: an address is written by every log a request passes, so no secret stands in one that this
/// server receives, nor in one that it builds.
/// </summary>
public sealed class SecretsInAddressesGuardTests(RateLimitPolicyCoverageTests.BuiltApiEndpoints api)
    : IClassFixture<RateLimitPolicyCoverageTests.BuiltApiEndpoints>
{
    private static readonly string[] SecretNameEndings = ["token", "secret", "password", "ticket", "otp"];

    /// <summary>Over the endpoints the API really builds: a secret travels in the body, never as a route parameter.</summary>
    [Fact]
    public void NoRouteParameter_CarriesASecret()
    {
        var parameters = api.Endpoints.OfType<RouteEndpoint>()
            .SelectMany(endpoint => endpoint.RoutePattern.Parameters
                .Select(parameter => (Route: endpoint.RoutePattern.RawText, parameter.Name)))
            .ToList();

        parameters.Should().NotBeEmpty("the API has routes with parameters");
        parameters.Where(parameter => IsNamedAfterASecret(parameter.Name))
            .Should().BeEmpty("a secret in a path is written by the log of every server on its way");
    }

    /// <summary>
    /// A link that carries a token puts it after <c>#</c> (<c>EmailSettings</c>), the part a browser sends to
    /// nobody; the samples of the notification types show the same form.
    /// </summary>
    [Fact]
    public void NoAddressTheServerBuilds_CarriesATokenInItsQuery()
    {
        var sources = ApiSourceScan.ProductionSources()
            .Concat(ApiSourceScan.DatabaseScripts().Select(script => (File: script, Source: File.ReadAllText(script))))
            .ToList();

        sources.Should().Contain(source => source.File.EndsWith("EmailSettings.cs", StringComparison.Ordinal))
            .And.Contain(source => source.File.EndsWith("10_NotificationTypes.sql", StringComparison.Ordinal));
        sources.Where(source => Regex.IsMatch(source.Source, "[?&]token=", RegexOptions.IgnoreCase))
            .Select(source => source.File)
            .Should().BeEmpty("a query reaches the web server, its log and the Referer of the page's own files");
    }

    /// <summary>
    /// By the ending, so that <c>invitationToken</c> counts too. <c>code</c> alone by the whole name: a language
    /// code or an application code is no secret.
    /// </summary>
    private static bool IsNamedAfterASecret(string name) =>
        name.Equals("code", StringComparison.OrdinalIgnoreCase)
        || SecretNameEndings.Any(ending => name.EndsWith(ending, StringComparison.OrdinalIgnoreCase));
}
