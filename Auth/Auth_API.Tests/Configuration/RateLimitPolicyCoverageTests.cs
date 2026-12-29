using System.Text.Json;
using System.Text.RegularExpressions;
using Asp.Versioning;
using Auth.Application.SystemSettings;
using Auth.Shared.RateLimiting;
using Auth_API.Common;
using Auth_API.Common.HealthChecks;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Gateway;
using Auth_API.Tests.Infrastructure;
using Auth_API.Tests.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// Keeps the named rate-limit policies and the endpoints that opt into them in
/// agreement.
///
/// There is no default bucket in this process, deliberately: a shared limiter on
/// an auth surface lets one caller lock everyone out. The cost of that choice is
/// that an endpoint with no <c>[EnableRateLimiting]</c> is simply unlimited here, and
/// nothing but this class says so — which is how <c>POST /apikeys/validate</c> (since OI-128 PR B,
/// <c>POST /app/machine/apikeys/validate</c>) came to run a full
/// Argon2id verify per candidate key, at nineteen megabytes each, as many times a
/// second as a caller cared to ask.
///
/// What is held, read from the endpoints the API really builds, the controllers' and those
/// Program.cs maps outside them, so a policy or an exemption is seen however it was attached:
///
/// An endpoint anyone may call names a policy, or stands in the named exemptions with its
/// reason (<see cref="AnonymousEndpointExemptions"/>; OI-326 B2, I2).
///
/// An endpoint that needs a sign-in is counted on its caller, by a policy here or by the
/// gateway's route to it (S14).
///
/// An endpoint that takes a file names the upload ceiling (S14).
///
/// A policy an endpoint names is registered. The name is a magic string on both sides, and
/// referencing one that was never registered throws only when that endpoint is first hit, so
/// it survives every test that does not exercise it.
/// </summary>
public class RateLimitPolicyCoverageTests : IClassFixture<RateLimitPolicyCoverageTests.BuiltApiEndpoints>
{
    private readonly BuiltApiEndpoints _built;

    public RateLimitPolicyCoverageTests(BuiltApiEndpoints built) => _built = built;

    #region OI-326 B2: every anonymous endpoint names a policy, or a reason

    /// <summary>
    /// T-C1: at the head, no endpoint anyone may call is unbounded by this process without a
    /// reason, and every exemption names an endpoint that exists and names no policy. The count is
    /// written here: a new anonymous endpoint is a decision, made where its policy is.
    /// </summary>
    [Fact]
    public void EveryAnonymousEndpoint_NamesAPolicy_OrStandsInTheExemptions()
    {
        var seen = _built.Endpoints.Select(Seen).ToList();

        CoverageViolations(seen, AnonymousEndpointExemptions.Reasons).Should().BeEmpty();
        seen.Count(endpoint => endpoint.Anonymous).Should().Be(59, "the 57 controller actions anyone may call, and the two health probes");
        AnonymousEndpointExemptions.Reasons.Values.Should().OnlyContain(reason => reason.Length > 0, "each exemption says why");
    }

    /// <summary>T-C1, the first case: an endpoint anyone may call, with neither a policy nor an exemption.</summary>
    [Fact]
    public void TheGuard_FailsOnAnAnonymousEndpoint_WithNeitherAPolicyNorAnExemption()
    {
        SeenEndpoint[] endpoints = [new("AController.Open", Anonymous: true, Policy: null)];

        CoverageViolations(endpoints, new Dictionary<string, string>())
            .Should().ContainSingle().Which.Should().Contain("AController.Open");
    }

    /// <summary>T-C1, the second case: an exemption for an endpoint that names a policy.</summary>
    [Fact]
    public void TheGuard_FailsOnAnExemption_ForAnEndpointThatNamesAPolicy()
    {
        SeenEndpoint[] endpoints = [new("AController.Limited", Anonymous: true, Policy: "login")];

        CoverageViolations(endpoints, new Dictionary<string, string> { ["AController.Limited"] = "a read" })
            .Should().ContainSingle().Which.Should().Contain("\"login\"");
    }

    /// <summary>
    /// Review round 2 (R2-9): an exemption names one endpoint. A second route on an exempt action
    /// would be a second endpoint the exemption covers without anyone deciding it.
    /// </summary>
    [Fact]
    public void TheGuard_FailsOnAnExemption_ThatMatchesMoreThanOneEndpoint()
    {
        SeenEndpoint[] endpoints =
        [
            new("AController.Read", Anonymous: true, Policy: null),
            new("AController.Read", Anonymous: true, Policy: null),
        ];

        CoverageViolations(endpoints, new Dictionary<string, string> { ["AController.Read"] = "a read" })
            .Should().ContainSingle().Which.Should().Contain("2 endpoints");
    }

    /// <summary>
    /// Review round 2 (R2-9): the guard's host maps the controllers and the probes as Program.cs
    /// does. A convention chained on either in Program.cs (an AllowAnonymous, a DisableRateLimiting)
    /// would change every endpoint the guard reads, so both are pinned as whole statements.
    /// </summary>
    [Fact]
    public void ProgramMapsTheControllersAndTheProbes_AsWholeStatements()
    {
        var program = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "Program.cs"));

        Regex.Matches(program, @"(?m)^app\.MapControllers\(\);\r?$").Should().ContainSingle("nothing is chained on the controllers' mapping");
        Regex.Matches(program, @"(?m)^app\.MapHealthProbes\(WriteHealthResponse\);\r?$").Should().ContainSingle("nothing is chained on the probes' mapping");
    }

    /// <summary>T-C1, the third case: an exemption for an endpoint that no longer exists.</summary>
    [Fact]
    public void TheGuard_FailsOnAnExemption_ForAnEndpointThatNoLongerExists()
    {
        SeenEndpoint[] endpoints = [new("AController.Limited", Anonymous: true, Policy: "login")];

        CoverageViolations(endpoints, new Dictionary<string, string> { ["AController.Gone"] = "a read" })
            .Should().ContainSingle().Which.Should().Contain("AController.Gone");
    }

    /// <summary>
    /// What the guard finds wrong: an endpoint anyone may call that names neither a policy nor an
    /// exemption; an exemption whose endpoint names a policy; an exemption no built endpoint has.
    /// </summary>
    internal static IReadOnlyList<string> CoverageViolations(
        IReadOnlyCollection<SeenEndpoint> endpoints, IReadOnlyDictionary<string, string> exemptions)
    {
        var violations = endpoints
            .Where(endpoint => endpoint.Anonymous && endpoint.Policy is null && !exemptions.ContainsKey(endpoint.Name))
            .Select(endpoint => $"{endpoint.Name}: anyone may call it, and it names neither a policy nor an exemption")
            .ToList();

        foreach (var exempt in exemptions.Keys)
        {
            var named = endpoints.Where(endpoint => endpoint.Name == exempt).ToList();
            if (named.Count == 0)
            {
                violations.Add($"{exempt}: exempt, but no endpoint of that name is built");
            }
            else if (named.Count > 1)
            {
                violations.Add($"{exempt}: exempt, but {named.Count} endpoints carry that name; an exemption names one endpoint");
            }
            else if (named.FirstOrDefault(endpoint => endpoint.Policy is not null) is { } limited)
            {
                violations.Add($"{exempt}: exempt, but it names the policy \"{limited.Policy}\"");
            }
        }

        return violations;
    }

    /// <summary>An endpoint as the guard sees it: its name, whether anyone may call it, and the policy it names.</summary>
    internal sealed record SeenEndpoint(string Name, bool Anonymous, string? Policy);

    /// <summary>
    /// A built endpoint as the guard sees it. Anyone may call it when it allows anyone, or names no
    /// authorization at all; its policy is the one it opts into, none when it opts out.
    /// </summary>
    private static SeenEndpoint Seen(Endpoint endpoint) => new(
        endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action
            ? $"{action.ControllerTypeInfo.Name}.{action.MethodInfo.Name}"
            : (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? endpoint.DisplayName ?? "?",
        endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null || endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Count == 0,
        endpoint.Metadata.GetMetadata<DisableRateLimitingAttribute>() is null
            ? endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName
            : null);

    /// <summary>
    /// Every endpoint Program.cs maps outside Development (pinned by RateLimitSubjectGuardTests): the
    /// controllers' and the health probes, built once for this class, enumerated and never invoked.
    /// The API document, mapped in Development alone, is not built here.
    /// </summary>
    public sealed class BuiltApiEndpoints : IAsyncLifetime
    {
        private const string Selected = "routing.selected";
        private IHost _host = null!;

        public IReadOnlyList<Endpoint> Endpoints => _host.Services.GetRequiredService<EndpointDataSource>().Endpoints;

        /// <summary>
        /// The endpoint the API's routing selects for a request, or null; none runs (OI-326 PR C:
        /// NetworkCountedEndpointsGuardTests asks it which endpoint a path reaches).
        /// </summary>
        public async Task<Endpoint?> SelectAsync(string method, string path)
        {
            var context = await _host.GetTestServer().SendAsync(request =>
            {
                request.Request.Method = method;
                request.Request.Path = path;
            });
            return context.Items.TryGetValue(Selected, out var endpoint) ? endpoint as Endpoint : null;
        }

        public async Task InitializeAsync()
        {
            _host = await new HostBuilder()
                .ConfigureWebHost(web => web
                    .UseTestServer()
                    .ConfigureServices(services =>
                    {
                        services.AddRouting();
                        services.AddControllers().ConfigureApplicationPartManager(parts =>
                        {
                            parts.ApplicationParts.Clear();
                            parts.ApplicationParts.Add(new AssemblyPart(typeof(ClientAddressResolver).Assembly));
                        });
                        services.AddApiVersioning(options =>
                        {
                            options.DefaultApiVersion = new ApiVersion(1, 0);
                            options.AssumeDefaultVersionWhenUnspecified = true;
                            options.ApiVersionReader = new UrlSegmentApiVersionReader();
                        }).AddMvc();
                        services.AddHealthChecks();
                    })
                    .Configure(app =>
                    {
                        app.UseRouting();
                        app.Use((HttpContext context, RequestDelegate _) =>
                        {
                            context.Items[Selected] = context.GetEndpoint();
                            return Task.CompletedTask;
                        });
                        app.UseEndpoints(endpoints =>
                        {
                            endpoints.MapHealthProbes((_, _) => Task.CompletedTask);
                            endpoints.MapControllers();
                        });
                    }))
                .StartAsync();
        }

        public async Task DisposeAsync()
        {
            await _host.StopAsync();
            _host.Dispose();
        }
    }

    #endregion

    #region S14: every endpoint that needs a sign-in is counted on its caller

    /// <summary>
    /// The policies that count whoever calls: the person or the network, the application, the calling
    /// application's own checks. <c>image-upload</c> and <c>public-surface</c> bound the process, not a
    /// caller, and are left out. A new policy is decided here.
    /// </summary>
    private static readonly string[] CountsItsCaller = [.. RateLimitSubjectMvcMetadataTests.CallerPolicies, "app-read", "apikey-validate"];

    /// <summary>
    /// An endpoint that needs a sign-in is counted on its caller by a policy of this process, or by the
    /// gateway: its route there is on a bucket that counts the verified person, and the endpoint is one
    /// that counts the person. The route is the one YARP itself picks from the gateway's own settings.
    /// </summary>
    [Fact]
    public async Task EverySignedInEndpoint_IsCountedOnItsCaller_HereOrAtTheGateway()
    {
        await using var gateway = await BuiltGatewayRoutes.StartAsync();
        var leftToTheGateway = _built.Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => Seen(endpoint) is { Anonymous: false } seen && !CountsItsCaller.Contains(seen.Policy))
            .SelectMany(endpoint => endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods
                .Select(method => (Endpoint: endpoint, Method: method, Path: NetworkCountedEndpointsGuardTests.PathOf(endpoint))))
            .ToList();

        var uncounted = new List<string>();
        foreach (var (endpoint, method, path) in leftToTheGateway)
        {
            var route = await gateway.RouteOfAsync(method, path);
            if (!RateLimitSubject.CountsPerson(endpoint, JwtBearerDefaults.AuthenticationScheme)
                || route?.RateLimiterPolicy is not ("api" or "auth" or "admin"))
            {
                uncounted.Add($"{method} {path}");
            }
        }

        leftToTheGateway.Should().HaveCountGreaterThan(200, "the scan must reach the endpoints that need a sign-in");
        uncounted.Should().BeEquivalentTo(
            ["GET /api/v1/Auth/userinfo", "POST /api/v1/Auth/userinfo"],
            "an application's token, which names no person at the gateway: it reads one row, writes none and checks no "
            + "secret that can be guessed, so the general bucket bounds it. Any other endpoint names a policy that counts its caller");
    }

    #endregion

    /// <summary>
    /// A file is read and decoded in this process, so what bounds it is the process's own ceiling,
    /// whoever sends it.
    /// </summary>
    [Fact]
    public void EveryEndpointThatTakesAFile_NamesTheUploadCeiling()
    {
        var takesAFile = _built.Endpoints
            .Where(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action
                && action.Parameters.Any(parameter => TakesAFile(parameter.ParameterType)
                    || parameter.ParameterType.GetProperties().Any(property => TakesAFile(property.PropertyType))))
            .Select(Seen)
            .ToList();

        takesAFile.Should().NotBeEmpty("the scan must reach the uploads");
        takesAFile.Should().OnlyContain(endpoint => endpoint.Policy == "image-upload");
    }

    /// <summary>One file or several: a file of its own, a list, a collection.</summary>
    private static bool TakesAFile(Type type) =>
        type.IsAssignableTo(typeof(IFormFile)) || type.IsAssignableTo(typeof(IEnumerable<IFormFile>));

    /// <summary>S14: requests that wait on one public endpoint refuse no other, because no two share a ceiling.</summary>
    [Fact]
    public void EveryPublicEndpoint_HasACeilingOfItsOwn()
    {
        var ceilings = _built.Endpoints
            .Where(endpoint => Seen(endpoint).Policy == "public-surface")
            .Select(endpoint =>
            {
                var context = new DefaultHttpContext();
                context.SetEndpoint(endpoint);
                return PublicSurfaceCeiling.Partition(context, settingsVersion: 0).PartitionKey;
            })
            .ToList();

        ceilings.Should().HaveCount(5).And.OnlyHaveUniqueItems();
    }

    /// <summary>The attribute wins over a policy the same endpoint names, so that policy would hold nothing.</summary>
    [Fact]
    public void NoEndpoint_SwitchesTheLimiterOff() =>
        _built.Endpoints.Where(endpoint => endpoint.Metadata.GetMetadata<DisableRateLimitingAttribute>() is not null)
            .Select(endpoint => endpoint.DisplayName).Should().BeEmpty();

    [Fact]
    public void EveryPolicyAnEndpointAsksFor_IsRegistered()
    {
        var program = File.ReadAllText(Path.Combine(SolutionDirectory(), "Auth_API", "Program.cs"));

        var registered = Regex.Matches(program, @"(?m)^\s*options\.AddPolicy\(""(?<name>[^""]+)""")
            .Select(match => match.Groups["name"].Value)
            .ToHashSet(StringComparer.Ordinal);

        registered.Should().NotBeEmpty("Program.cs registers the named policies");

        // From the built endpoints, so a name is seen however it was attached: an attribute, a
        // constant, or a call where the endpoint is mapped.
        var asked = _built.Endpoints.Select(Seen).Where(endpoint => endpoint.Policy is not null).ToList();
        asked.Should().HaveCountGreaterThan(50, "the scan must reach the endpoints that name a policy");

        asked.Where(endpoint => !registered.Contains(endpoint.Policy!))
            .Select(endpoint => $"{endpoint.Name} asks for \"{endpoint.Policy}\"")
            .Should().BeEmpty(
                "a policy name that was never registered throws at the first request to that endpoint "
                + "and nowhere else, so it ships looking fine");
    }

    [Fact]
    public void EveryRegisteredPolicy_IsConfigurable()
    {
        var root = SolutionDirectory();
        var program = File.ReadAllText(Path.Combine(root, "Auth_API", "Program.cs"));

        // Every limit read from configuration must also be a field the console can
        // edit. A limit that exists only in appsettings is invisible to the person
        // who needs to raise it at three in the morning.
        var keys = Regex.Matches(program, @"GetValue\(""RateLimiting:(?<field>[^""]+)""")
            .Select(match => match.Groups["field"].Value)
            .Distinct()
            .ToList();

        keys.Should().NotBeEmpty("the policies read their limits from configuration");

        // In THIS process's section. OI-280: the check once searched the whole registry
        // file for the name, and the gateway's section carries fields of the same names
        // (Token, Register, RegistrationFollowup, PasskeyLookup), so a row removed from
        // RateLimiting while its twin stayed in GatewayRateLimiting passed unseen.
        var section = SystemSettingsRegistry.TryGet("RateLimiting");
        section.Should().NotBeNull();

        var missing = keys
            .Where(field => SystemSettingsRegistry.TryGetField(section!, field) is null)
            .ToList();

        missing.Should().BeEmpty("SystemSettingsRegistry must expose every RateLimiting field as an editable setting");
    }

    /// <summary>
    /// Each of these limits is written down three times — as the fallback
    /// <c>GetValue</c> is given in Program.cs, as the file-layer value in
    /// appsettings.json, and as the registry's DefaultValue — and nothing in the
    /// compiler ties the three together.
    ///
    /// <para>
    /// Drift between them is silent and each way of drifting misleads someone
    /// different. The registry's copy is the number the console prints under
    /// "Default", so a stale one tells an administrator the system reverts to a
    /// value it does not. The Program.cs copy is what actually runs whenever a
    /// deployment ships without that key in its appsettings — the ordinary state
    /// of a rolling upgrade that adds a limit — so a stale one is a throttle
    /// nobody chose, enforced in production, agreeing with no file in the repo.
    /// </para>
    ///
    /// <para>
    /// The gateway's half of this has been guarded since its section was written
    /// (GatewayRateLimitingParityTests). This is the same guard for the limits
    /// this process applies to itself.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryLimit_ReadsTheSameNumberFromAllThreeOfItsHomes()
    {
        var root = SolutionDirectory();
        var program = File.ReadAllText(Path.Combine(root, "Auth_API", "Program.cs"));

        var section = SystemSettingsRegistry.TryGet("RateLimiting");
        section.Should().NotBeNull();

        using var settings = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(root, "Auth_API", "appsettings.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

        var fileLayer = settings.RootElement.GetProperty("RateLimiting");

        var fallbacks = Regex.Matches(program, @"GetValue\(""RateLimiting:(?<field>[^""]+)"",\s*(?<value>\d+)\)")
            .Select(match => (Field: match.Groups["field"].Value, Value: long.Parse(match.Groups["value"].Value)))
            .ToList();

        fallbacks.Should().NotBeEmpty("the policies pass a literal fallback to every GetValue");

        var disagreements = new List<string>();
        foreach (var (field, codeFallback) in fallbacks)
        {
            if (!fileLayer.TryGetProperty(field, out var fileValue))
            {
                disagreements.Add($"{field}: absent from appsettings.json");
                continue;
            }

            if (fileValue.GetInt64() != codeFallback)
            {
                disagreements.Add($"{field}: Program.cs says {codeFallback}, appsettings.json says {fileValue.GetInt64()}");
            }

            var registryField = SystemSettingsRegistry.TryGetField(section!, field);
            if (registryField is null)
            {
                // Reported by EveryRegisteredPolicy_IsConfigurable with its own reason.
                continue;
            }

            if (Convert.ToInt64(registryField.DefaultValue) != codeFallback)
            {
                disagreements.Add(
                    $"{field}: Program.cs says {codeFallback}, the registry default says {registryField.DefaultValue}");
            }
        }

        disagreements.Should().BeEmpty();
    }

    /// <summary>
    /// The mirror of the rule above: a key sitting in appsettings that no policy
    /// reads is a limit no endpoint applies. Three of them lived here once,
    /// feeding a policy nothing was attached to, while the console offered them
    /// as live controls.
    /// </summary>
    [Fact]
    public void NoLimitSitsInTheFile_WithoutAPolicyThatReadsIt()
    {
        var root = SolutionDirectory();
        var program = File.ReadAllText(Path.Combine(root, "Auth_API", "Program.cs"));

        var read = Regex.Matches(program, @"GetValue\(""RateLimiting:(?<field>[^""]+)""")
            .Select(match => match.Groups["field"].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        using var settings = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(root, "Auth_API", "appsettings.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

        settings.RootElement.GetProperty("RateLimiting").EnumerateObject()
            // Underscore-prefixed keys are this repository's comment convention.
            .Where(property => !property.Name.StartsWith('_'))
            .Select(property => property.Name)
            .Where(name => !read.Contains(name))
            .Should().BeEmpty("a limit no policy reads throttles nothing while looking like a setting");
    }

    /// <summary>
    /// S13 (RL4, ARR-0412): the bot check's per-address allowance has no endpoint, so no
    /// <c>[EnableRateLimiting]</c> names it; its pair is named here, in its three homes, so the
    /// walk above cannot lose it unseen.
    /// </summary>
    [Theory]
    [InlineData("BotFallbackPermitLimit", 5)]
    [InlineData("BotFallbackWindowSeconds", 300)]
    public void TheBotFallbackAllowance_ReadsTheSameNumberFromAllThreeOfItsHomes(string field, long expected)
    {
        var root = SolutionDirectory();
        var program = File.ReadAllText(Path.Combine(root, "Auth_API", "Program.cs"));

        program.Should().Contain($"GetValue(\"RateLimiting:{field}\", {expected})", "Program.cs reads it with this fallback");

        using var settings = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(root, "Auth_API", "appsettings.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        settings.RootElement.GetProperty("RateLimiting").GetProperty(field).GetInt64().Should().Be(expected);

        var registryField = SystemSettingsRegistry.TryGetField(SystemSettingsRegistry.TryGet("RateLimiting")!, field);
        registryField.Should().NotBeNull();
        Convert.ToInt64(registryField!.DefaultValue).Should().Be(expected);
        if (field == "BotFallbackPermitLimit")
        {
            registryField.Max.Should().Be(10, "at most half the login default: an outage never hands a robot more");
        }
    }

    private static string SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Auth.sln")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the tests must run from inside the solution tree");
        return directory!.FullName;
    }
}
