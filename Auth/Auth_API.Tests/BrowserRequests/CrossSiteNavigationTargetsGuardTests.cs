using System.Text.RegularExpressions;
using Auth.Shared.Http;
using Auth_API.Tests.Configuration;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Auth_API.Tests.BrowserRequests;

/// <summary>
/// OI-326 B3, review round 3 (row 475 (d)): the API marks the endpoints people are sent to from
/// other sites, and the gateway, which reads none of the API's endpoints, lists the same set as
/// paths. Both lists decide which navigations from another site pass, so they must name the same
/// endpoints, in both directions: an endpoint marked at the API but missing from the gateway's
/// list is refused at the edge, and a path on the gateway's list the API does not mark is let
/// through at the edge and refused behind it. The gateway's own probes, which it answers itself,
/// are the one allowed difference.
/// </summary>
public sealed class CrossSiteNavigationTargetsGuardTests(RateLimitPolicyCoverageTests.BuiltApiEndpoints api)
    : IClassFixture<RateLimitPolicyCoverageTests.BuiltApiEndpoints>
{
    [Fact]
    public void TheApisMarkedEndpoints_AreTheGatewaysList_InBothDirections()
    {
        var marked = MarkedEndpoints().Select(endpoint => Normalized(endpoint.RoutePattern.RawText!)).ToHashSet();
        var listed = CrossSiteNavigationTargets.Templates.Select(Normalized).ToHashSet();
        var gatewayOnly = GatewaysOwnProbes().Select(Normalized).ToHashSet();

        marked.Should().HaveCountGreaterThan(5, "the scan must find the API's marked endpoints");
        marked.Except(listed).Should().BeEmpty("every endpoint the API marks is on the gateway's list");
        listed.Except(marked).Except(gatewayOnly).Should().BeEmpty(
            "every path on the gateway's list is an endpoint the API marks, but the gateway's own probes");
        gatewayOnly.Should().NotBeEmpty("the scan must find the gateway's own probes");
    }

    [Fact]
    public void EveryMarkedAction_AnswersGetAlone()
    {
        foreach (var endpoint in MarkedEndpoints())
        {
            if (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>() is { } methods)
            {
                methods.HttpMethods.Should().Equal(["GET"],
                    "{0} is reached by a navigation, which is a GET, and no other method is marked with it", endpoint.RoutePattern.RawText);
            }
        }
    }

    private IEnumerable<RouteEndpoint> MarkedEndpoints() =>
        api.Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<NavigableFromOtherSitesAttribute>() is not null);

    /// <summary>The paths the gateway maps itself (<c>app.MapHealthChecks</c>), which it never forwards.</summary>
    private static IEnumerable<string> GatewaysOwnProbes() =>
        Regex.Matches(
                File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "API_Gateway", "Program.cs")),
                @"app\.MapHealthChecks\(""(?<path>[^""]+)""")
            .Select(match => match.Groups["path"].Value);

    /// <summary>A template as both lists spell it: from the root, in lowercase, each parameter as <c>{}</c>.</summary>
    private static string Normalized(string template) =>
        "/" + Regex.Replace(template.Trim('/'), @"\{[^}]*\}", "{}").ToLowerInvariant();
}
