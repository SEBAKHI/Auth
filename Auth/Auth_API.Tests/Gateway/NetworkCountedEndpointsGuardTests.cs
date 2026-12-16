using System.Text.RegularExpressions;
using Auth.Shared.RateLimiting;
using Auth_API.Tests.Configuration;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// OI-326 PR C, T-G2: the gateway's list of endpoints counted on the network
/// (<see cref="NetworkCountedEndpoints"/>) is the API's, read from the API's built endpoints with the
/// API's own rule (<see cref="RateLimitSubject.CountsPerson"/> for the platform scheme), in both
/// directions. An endpoint missing from the list would count its caller's person at the edge where the
/// API counts the network (an attacker's own token on someone else's sign-in, I1); one listed but not
/// the API's would count a person on the network. And no endpoint that counts the person is matched by
/// the list at all: a template there must not reach another endpoint's path.
/// </summary>
public sealed class NetworkCountedEndpointsGuardTests(RateLimitPolicyCoverageTests.BuiltApiEndpoints api)
    : IClassFixture<RateLimitPolicyCoverageTests.BuiltApiEndpoints>
{
    private const string AGuid = "6f9619ff-8b86-d011-b42d-00c04fc964ff";

    [Fact]
    public void TheList_IsTheEndpointsTheApiCountsOnTheNetwork_InBothDirections()
    {
        var counted = Endpoints(countsPerson: false).Select(endpoint => endpoint.Key).ToHashSet();
        var listed = NetworkCountedEndpoints.Entries.Select(entry => Key(entry.Method ?? "*", entry.Template)).ToHashSet();

        counted.Should().HaveCountGreaterThan(50, "the scan must reach the API's endpoints");
        counted.Except(listed).Should().BeEmpty("every endpoint the API counts on the network is listed");
        listed.Except(counted).Should().BeEmpty("every listed endpoint is one the API counts on the network");
        listed.Should().HaveCount(NetworkCountedEndpoints.Entries.Count, "no entry is listed twice");
    }

    [Fact]
    public void NoEndpointThatCountsThePerson_IsMatchedByTheList()
    {
        var persons = Endpoints(countsPerson: true).ToList();
        persons.Should().HaveCountGreaterThan(200, "the scan must reach the person endpoints");

        var matched = persons
            .SelectMany(endpoint => new[] { "x", AGuid }.Select(value => (endpoint.Key, endpoint.Method, Path: Sample(endpoint.Template, value))))
            .Where(sample => (sample.Method == "*" ? ["GET", "POST", "PUT", "PATCH", "DELETE"] : new[] { sample.Method })
                .Any(method => NetworkCountedEndpoints.Contains(method, sample.Path)))
            .Select(sample => $"{sample.Key} at {sample.Path}")
            .ToList();

        matched.Should().BeEmpty("a listed template must reach no endpoint that counts the person");
    }

    [Fact]
    public void EveryListedEndpoint_IsMatchedOnItsOwnPath()
    {
        foreach (var entry in NetworkCountedEndpoints.Entries)
        {
            NetworkCountedEndpoints.Contains(entry.Method ?? "GET", Sample(entry.Template, "x"))
                .Should().BeTrue("{0} {1} must reach its own endpoint", entry.Method ?? "*", entry.Template);
        }
    }

    [Theory]
    [InlineData(AGuid, true)]
    [InlineData("6F9619FF8B86D011B42D00C04FC964FF", true)]
    [InlineData("{6f9619ff-8b86-d011-b42d-00c04fc964ff}", true)]
    [InlineData("not-a-guid", false)]
    [InlineData("6f9619ff", false)]
    public void TheGuidConstraint_HoldsAsTheApisRouteConstraintHolds(string id, bool listed) =>
        NetworkCountedEndpoints.Contains("POST", $"/api/v1/Users/{id}/password-reset").Should().Be(listed,
            "the API's guid route constraint reads the segment with Guid.TryParse");

    [Theory]
    [InlineData("GET", "/api/v1/Auth/login", false)]
    [InlineData("POST", "/api/v1/Auth/login", true)]
    [InlineData("POST", "/api/v1/auth/LOGIN/", true)]
    [InlineData("POST", "/api/v1/Auth/login/more", false)]
    [InlineData("HEAD", "/health", true)]
    public void AnEntry_MatchesItsMethodAndItsWholePath(string method, string path, bool listed) =>
        NetworkCountedEndpoints.Contains(method, path).Should().Be(listed);

    private IEnumerable<(string Key, string Method, string Template)> Endpoints(bool countsPerson) =>
        api.Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => RateLimitSubject.CountsPerson(endpoint, JwtBearerDefaults.AuthenticationScheme) == countsPerson)
            .SelectMany(endpoint =>
            {
                var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } declared ? declared : ["*"];
                return methods.Select(method => (Key(method, endpoint.RoutePattern.RawText!), method, endpoint.RoutePattern.RawText!));
            });

    /// <summary>
    /// An endpoint as both lists spell it: its method, and its template from the root, in lowercase,
    /// each parameter as <c>{}</c>, or <c>{:constraint}</c> for a constraint the gateway must honour
    /// (the API version is any value at the gateway, whose routes already take only versions).
    /// </summary>
    private static string Key(string method, string template)
    {
        var path = "/" + template.Trim('/');
        path = Regex.Replace(path, @"\{[^}:]+:apiVersion\}", "{}");
        path = Regex.Replace(path, @"\{[^}:]+:([^}]+)\}", "{:$1}");
        path = Regex.Replace(path, @"\{[^}:]+\}", "{}");
        return $"{method.ToUpperInvariant()} {path.ToLowerInvariant()}";
    }

    /// <summary>A path the template matches: the version 1, a GUID where the template asks for one, else <paramref name="value"/>.</summary>
    private static string Sample(string template, string value)
    {
        var path = "/" + template.Trim('/');
        path = Regex.Replace(path, @"\{[^}:]+:apiVersion\}", "1");
        path = Regex.Replace(path, @"\{[^}:]+:guid\}", AGuid);
        return Regex.Replace(path, @"\{[^}]+\}", value);
    }
}
