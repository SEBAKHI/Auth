using System.Text.RegularExpressions;
using Auth.Shared.RateLimiting;
using Auth_API.Tests.Configuration;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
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
public sealed class NetworkCountedEndpointsGuardTests(
    RateLimitPolicyCoverageTests.BuiltApiEndpoints api, Xunit.Abstractions.ITestOutputHelper output)
    : IClassFixture<RateLimitPolicyCoverageTests.BuiltApiEndpoints>
{
    private const string AGuid = "6f9619ff-8b86-d011-b42d-00c04fc964ff";

    private static readonly string[] Methods = ["GET", "POST", "PUT", "PATCH", "DELETE"];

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

    /// <summary>
    /// Review round 1 (R2-5): the list agrees with the API's own routing on every path its templates spell.
    /// Where a literal of one template outranks a parameter of another, routing picks the literal's
    /// endpoint, and the list must count the path as that endpoint counts it. The paths: each template
    /// with its parameters at plain values, then each parameter in turn as every literal a template of
    /// the same length has at that position; and the one path any two templates spell together, where
    /// routing decides by their structure alone, since no template has an optional or catch-all part
    /// (R2-6 keeps it so for the list). A path routing gives no endpoint counts on a token's holder.
    /// </summary>
    [Fact]
    public async Task TheList_AgreesWithTheApisOwnRouting_OnEveryPathItsTemplatesSpell()
    {
        var templates = api.Endpoints.OfType<RouteEndpoint>().Select(Template)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(template => template.Split('/'))
            .ToList();
        templates.Should().NotContain(template => template.Any(segment => Regex.IsMatch(segment, @"\{[*][^}]*\}|\{[^}]*[?=][^}]*\}")),
            "no template has an optional, catch-all or default-valued part, or the paths below would not cover it");

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var template in templates)
        {
            paths.Add(Spell(template, position: -1, value: null));
            for (var position = 0; position < template.Length; position++)
            {
                if (!IsParameter(template[position]))
                {
                    continue;
                }

                var values = new[] { "x", AGuid }
                    .Concat(templates.Where(other => other.Length == template.Length && IsLiteral(other[position])).Select(other => other[position]));
                foreach (var value in values.Where(value => Satisfies(template[position], value)))
                {
                    paths.Add(Spell(template, position, value));
                }
            }
        }

        var pairs = 0;
        foreach (var first in templates)
        {
            foreach (var second in templates)
            {
                if (CommonPath(first, second) is { } common)
                {
                    pairs++;
                    paths.Add(common);
                }
            }
        }

        var routed = 0;
        var reached = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var disagreements = new List<string>();
        foreach (var path in paths)
        {
            foreach (var method in Methods)
            {
                if (await api.SelectAsync(method, path) is not RouteEndpoint selected)
                {
                    continue;
                }

                routed++;
                reached.Add(Template(selected));
                var person = RateLimitSubject.CountsPerson(selected, JwtBearerDefaults.AuthenticationScheme);
                if (NetworkCountedEndpoints.Contains(method, path) == person)
                {
                    disagreements.Add($"{method} {path}: routed to {selected.RoutePattern.RawText} ({(person ? "person" : "network")})");
                }
            }
        }

        output.WriteLine($"{paths.Count} paths ({pairs} pairs of templates spell a common one), {paths.Count * Methods.Length} requests, {routed} routed to an endpoint");
        templates.Select(template => string.Join('/', template)).Where(template => !reached.Contains(template))
            .Should().BeEmpty("the paths must reach every endpoint of the API, or the guard reads less than it claims");
        disagreements.Should().BeEmpty("the gateway counts as the API counts on every routed path (I1)");
    }

    /// <summary>
    /// R2-6: an entry uses only what the matcher reads as routing reads it: whole-segment parameters of any
    /// value, or a GUID. An optional, catch-all or default-valued parameter, or another constraint, would be
    /// read otherwise by the API.
    /// </summary>
    [Fact]
    public void EveryEntry_UsesOnlyWhatTheMatcherReadsAsRoutingDoes()
    {
        foreach (var entry in NetworkCountedEndpoints.Entries)
        {
            foreach (System.Text.RegularExpressions.Match parameter in Regex.Matches(entry.Template, @"\{([^}]*)\}"))
            {
                var body = parameter.Groups[1].Value;
                var constraint = body.Contains(':') ? body[(body.IndexOf(':') + 1)..] : null;
                body.Should().MatchRegex(@"^[A-Za-z][A-Za-z0-9]*(:guid)?$",
                    "{0}: no catch-all, optional or default value, and no constraint but guid ({1})", entry.Template, constraint ?? "none");
            }
        }
    }

    /// <summary>
    /// T-E7 (OI-326 PR E): the authorization endpoint and its resume name no rate-limit policy, so no request
    /// to either counts on its network: a resume writes no new pending request (owner, row 473), and what the
    /// two write is counted in their handler (R1, and the person's code budget). Both stay listed here, as
    /// anonymous endpoints the API never counts on a token's holder. Deliberate break: give the resume a
    /// policy again; red.
    /// </summary>
    [Fact]
    public void TheAuthorizationEndpointAndItsResume_NameNoRateLimitPolicy()
    {
        var authorize = api.Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText is { } route
                && (route.EndsWith("/Auth/authorize", StringComparison.OrdinalIgnoreCase)
                    || route.EndsWith("/Auth/authorize/resume", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        authorize.Should().HaveCount(2, "authorize and authorize/resume");
        authorize.Should().OnlyContain(
            endpoint => endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>() == null,
            "neither is counted on the network since PR E");
        authorize.Select(endpoint => Key("GET", endpoint.RoutePattern.RawText!))
            .Should().BeSubsetOf(NetworkCountedEndpoints.Entries.Select(entry => Key(entry.Method ?? "*", entry.Template)));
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
    // Review of #231 (R2-5): the whole path, to its very end; $ would match before a final newline.
    [InlineData("POST", "/api/v1/Auth/login\n", false)]
    [InlineData("POST", "/api/v1/Auth/login/\n", false)]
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

    private static string Template(RouteEndpoint endpoint) => "/" + endpoint.RoutePattern.RawText!.Trim('/');

    /// <summary>A path that reaches the endpoint: its template with each parameter at its plain value.</summary>
    internal static string PathOf(RouteEndpoint endpoint) => Spell(Template(endpoint).Split('/'), position: -1, value: null);

    private static bool IsLiteral(string segment) => !segment.Contains('{');

    private static bool IsParameter(string segment) => segment.StartsWith('{') && segment.EndsWith('}') && !IsVersion(segment);

    private static bool IsVersion(string segment) => Regex.IsMatch(segment, @"^v\{[^}]*\}$");

    /// <summary>The constraint of a whole-segment parameter, or null.</summary>
    private static string? Constraint(string parameter) =>
        parameter.IndexOf(':') is var colon and > 0 ? parameter[(colon + 1)..^1] : null;

    /// <summary>Whether <paramref name="value"/> passes the parameter's constraint as the API's routing reads it.</summary>
    private static bool Satisfies(string parameter, string value) => Constraint(parameter) switch
    {
        null => true,
        "guid" => Guid.TryParse(value, out _),
        "int" => int.TryParse(value, out _),
        var regex when regex.StartsWith("regex(", StringComparison.Ordinal) =>
            Regex.IsMatch(value, regex["regex(".Length..^1], RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        var other => throw new InvalidOperationException($"A route constraint this guard does not read: {other}"),
    };

    /// <summary>A value the parameter takes: x, unless its constraint asks for a GUID, a number or one of its words.</summary>
    private static string PlainValue(string parameter) =>
        new[] { "x", AGuid, "123", "heading", "body" }.First(value => Satisfies(parameter, value));

    /// <summary>
    /// The template spelled as a path: the version 1, each parameter as its plain value, and the one at
    /// <paramref name="position"/> as <paramref name="value"/>.
    /// </summary>
    private static string Spell(string[] template, int position, string? value) => string.Join('/', template.Select((segment, index) =>
        index == position ? value!
        : IsVersion(segment) ? Regex.Replace(segment, @"\{[^}]+\}", "1")
        : IsParameter(segment) ? PlainValue(segment)
        : segment));

    /// <summary>
    /// The path both templates spell, segment by segment: the literal where either has one (equal where
    /// both do, and passing the other's constraint), a value both parameters take where both have one; or
    /// null when no path matches both.
    /// </summary>
    private static string? CommonPath(string[] first, string[] second)
    {
        if (first.Length != second.Length || ReferenceEquals(first, second))
        {
            return null;
        }

        var path = new string[first.Length];
        for (var index = 0; index < first.Length; index++)
        {
            var (a, b) = (first[index], second[index]);
            if (IsLiteral(a) && IsLiteral(b))
            {
                if (!string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                path[index] = a;
            }
            else if (IsVersion(a) || IsVersion(b))
            {
                if (!(IsVersion(a) && IsVersion(b)))
                {
                    return null;
                }

                path[index] = Regex.Replace(a, @"\{[^}]+\}", "1");
            }
            else if (IsParameter(a) && IsParameter(b))
            {
                var both = new[] { "x", AGuid, "123", "heading", "body" }.FirstOrDefault(value => Satisfies(a, value) && Satisfies(b, value));
                if (both is null)
                {
                    return null;
                }

                path[index] = both;
            }
            else
            {
                var (parameter, literal) = IsParameter(a) ? (a, b) : (b, a);
                if (!IsParameter(parameter) || !IsLiteral(literal) || !Satisfies(parameter, literal))
                {
                    return null;
                }

                path[index] = literal;
            }
        }

        return string.Join('/', path);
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
