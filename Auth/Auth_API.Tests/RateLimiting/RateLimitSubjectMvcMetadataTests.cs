using Asp.Versioning;
using Auth.Shared.RateLimiting;
using Auth_API.Authorization;
using Auth_API.Common;
using Auth_API.Common.HealthChecks;
using Auth_API.Modules.Authentication.Controllers;
using Auth_API.Modules.UserManagement.Controllers;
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
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// T-A5 and the premises of the person rule (OI-326), on the endpoints the API really builds: MVC's,
/// from every controller of the API, and the health probes mapped outside them. The metadata
/// <see cref="RateLimitSubject.Caller"/> reads is the metadata these endpoints carry, inherited
/// actions, controller attributes and metadata added any other way included. Endpoints are only
/// enumerated, never invoked, so no controller dependency is needed.
/// </summary>
public sealed class RateLimitSubjectMvcMetadataTests : IAsyncLifetime
{
    /// <summary>The API's policies that count the signed-in person where an endpoint requires one.</summary>
    public static readonly string[] CallerPolicies =
    [
        "login", "register", "registration-followup", "sign-in-page",
        "passkey-lookup", "external-code", "password-reset", "two-factor-email-code"
    ];

    /// <summary>
    /// T-A5: every signed-in endpoint of those policies that counts on its person, and why its
    /// mail, if it sends any, can only reach the caller's own address.
    /// </summary>
    private static readonly Dictionary<string, string> CountedOnThePerson = new()
    {
        ["AuthController.RequestPasswordSetupLink"] = "the link goes to the caller's own address",
        ["AuthController.SendVerificationEmail"] = "the code goes to the caller's own address",
        ["PasskeysController.BeginRegistration"] = "the caller's own passkey; no mail",
        ["PasskeysController.CompleteRegistration"] = "the caller's own passkey; any notice goes to the caller",
        ["PasskeysController.Remove"] = "the caller's own passkey; any notice goes to the caller",
        ["PasskeysController.List"] = "a read of the caller's own passkeys",
        ["PasskeysController.Rename"] = "the caller's own passkey; no mail",
        ["PasskeysController.SendRegistrationEmailCode"] = "the code goes to the caller's own address",
        ["ReauthenticationController.GetOptions"] = "a read of the caller's own methods",
        ["ReauthenticationController.Prove"] = "the caller proves their own credential; no mail",
        ["ReauthenticationController.ProveWithPasskey"] = "the caller proves their own passkey; no mail",
        ["ReauthenticationController.SendEmailCode"] = "the code goes to the caller's own address",
        ["SecretsController.RequestOperationChallenge"] = "the code goes to the requesting administrator's own address",
        ["SecretsController.VerifyOperationChallenge"] = "checks the administrator's own code; no mail",
        ["TwoFactorController.BeginReplacement"] = "the caller's own second factor",
        ["TwoFactorController.ConfirmEmailCode"] = "the caller's own second factor",
        ["TwoFactorController.ConfirmReplacement"] = "the caller's own second factor; any notice goes to the caller",
        ["TwoFactorController.DisableEmailCode"] = "the code goes to the caller's own address",
        ["TwoFactorController.EnableEmailCode"] = "the code goes to the caller's own address",
        ["TwoFactorController.RegenerateRecoveryCodes"] = "the caller's own codes; any notice goes to the caller",
        ["TwoFactorController.SendEmailCode"] = "the code goes to the caller's own address",
        ["TwoFactorController.StepUp"] = "the caller proves their own second factor; no mail",
        ["UsersController.RequestMyAccountDeletion"] = "the caller's own account; mail goes to the caller",
        ["UsersController.SendMyDeletionCode"] = "the code goes to the caller's own address",
    };

    /// <summary>
    /// T-A5: signed-in actions that mail another person's address, or add many people at once (OI-341), marked to
    /// count on the network.
    /// </summary>
    private static readonly string[] CountedOnTheNetwork =
    [
        "UsersController.ResetTwoFactor",
        "UsersController.SendPasswordReset",
        "UsersController.SendWelcomeMessage",
        "UsersController.CreateUsersWithWelcome",
        "UsersController.CreateUsers",
        "UsersController.CheckNewAddresses"
    ];

    private IHost _host = null!;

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
                    app.UseEndpoints(endpoints =>
                    {
                        // Every endpoint Program.cs maps, the probes outside the controllers
                        // included (pinned by RateLimitSubjectGuardTests).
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

    private IReadOnlyList<Endpoint> Endpoints() =>
        _host.Services.GetRequiredService<EndpointDataSource>().Endpoints;

    private Endpoint EndpointOf(Type controller, string action) =>
        Endpoints().Single(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } descriptor
            && descriptor.ControllerTypeInfo.AsType() == controller
            && descriptor.MethodInfo.Name == action);

    private static string NameOf(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action
            ? $"{action.ControllerTypeInfo.Name}.{action.MethodInfo.Name}"
            : endpoint.DisplayName ?? "?";

    /// <summary>
    /// The person rule as <see cref="RateLimitSubject.Caller"/> reads it, for a request the default
    /// scheme verified: <see cref="IAuthorizeData"/>, no <see cref="IAllowAnonymous"/>, and no
    /// other scheme named.
    /// </summary>
    private static bool RequiresAPerson(Endpoint endpoint)
    {
        var authorize = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
        return endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null
            && authorize.Count > 0
            && authorize.All(data => string.IsNullOrWhiteSpace(data.AuthenticationSchemes)
                || data.AuthenticationSchemes == JwtBearerDefaults.AuthenticationScheme);
    }

    private List<Endpoint> SignedInEndpointsOfCallerPolicies() =>
        Endpoints()
            .Where(endpoint => endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName is { } policy
                && CallerPolicies.Contains(policy, StringComparer.Ordinal))
            .Where(RequiresAPerson)
            .ToList();

    /// <summary>
    /// T-A5: a new signed-in endpoint on one of these policies fails here until someone decides
    /// whether its mail can reach another person's address. Read from the built endpoints, so an
    /// action a controller inherits, or a policy set on a controller, is seen too.
    /// </summary>
    [Fact]
    public void EverySignedInEndpointOfACallerPolicy_IsClassified()
    {
        var signedIn = SignedInEndpointsOfCallerPolicies();
        signedIn.Should().HaveCountGreaterThan(0);

        signedIn.Where(endpoint => endpoint.Metadata.GetMetadata<RateLimitByNetworkAttribute>() is null).Select(NameOf)
            .Should().BeEquivalentTo(CountedOnThePerson.Keys, "each counts on its person: its mail reaches only the caller");
        signedIn.Where(endpoint => endpoint.Metadata.GetMetadata<RateLimitByNetworkAttribute>() is not null).Select(NameOf)
            .Should().BeEquivalentTo(CountedOnTheNetwork, "each mails another person's address, or adds many people, so it counts on the network");
    }

    /// <summary>The marker means nothing off a signed-in endpoint of a caller policy: it is never stray.</summary>
    [Fact]
    public void TheMarker_SitsOnlyOnSignedInEndpointsOfACallerPolicy()
    {
        var marked = Endpoints().Where(endpoint => endpoint.Metadata.GetMetadata<RateLimitByNetworkAttribute>() is not null).ToList();

        marked.Should().HaveCountGreaterThan(0);
        marked.Should().OnlyContain(endpoint => SignedInEndpointsOfCallerPolicies().Contains(endpoint));
    }

    /// <summary>
    /// The endpoints outside the controllers are classified from their built metadata like every
    /// other one, so a caller policy reaches the classification however it was attached
    /// (<c>RequireRateLimiting</c>, <c>WithMetadata</c>, an attribute on a handler). Today they are
    /// the two probes, on the public-surface policy, whose ceilings are the process's.
    /// </summary>
    [Fact]
    public void TheEndpointsOutsideTheControllers_AreBuiltHere_OnThePublicSurfaceCeiling()
    {
        var outside = Endpoints().Where(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is null).ToList();

        outside.Select(endpoint => (endpoint as RouteEndpoint)?.RoutePattern.RawText)
            .Should().BeEquivalentTo(["/health", "/ready"]);
        outside.Should().OnlyContain(endpoint => endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>() != null
            && endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName == "public-surface");
    }

    /// <summary>
    /// The person rule reads the schemes an attribute names. A policy that names schemes of its own
    /// would authenticate with them, not the default one: every policy these endpoints name must
    /// name none (F7). Each is resolved through the API's own provider.
    /// </summary>
    [Fact]
    public async Task ThePoliciesOfTheSignedInEndpoints_NameNoAuthenticationScheme()
    {
        var provider = new PermissionPolicyProvider(Options.Create(new AuthorizationOptions()));
        var policies = SignedInEndpointsOfCallerPolicies()
            .SelectMany(endpoint => endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>())
            .Select(data => data.Policy)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();

        policies.Should().HaveCountGreaterThan(0, "the permission checks name policies");
        foreach (var name in policies)
        {
            var policy = await provider.GetPolicyAsync(name);
            policy.Should().NotBeNull("{0} resolves through the API's provider", name);
            policy!.AuthenticationSchemes.Should().BeEmpty("{0} authenticates with the default scheme", name);
        }
    }

    [Theory]
    [InlineData(nameof(UsersController.SendPasswordReset))]
    [InlineData(nameof(UsersController.SendWelcomeMessage))]
    [InlineData(nameof(UsersController.CreateUsersWithWelcome))]
    [InlineData(nameof(UsersController.CreateUsers))]
    [InlineData(nameof(UsersController.CheckNewAddresses))]
    [InlineData(nameof(UsersController.ResetTwoFactor))]
    public void TheMarkedActions_CarryTheMarkerOnTheirRealEndpoints(string action)
    {
        var endpoint = EndpointOf(typeof(UsersController), action);

        endpoint.Metadata.GetMetadata<RateLimitByNetworkAttribute>().Should().NotBeNull();
        endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("login");
        RequiresAPerson(endpoint).Should().BeTrue("a signed-in action: without the marker it would count per person");
    }

    [Fact]
    public void AnUnmarkedSignedInAction_CarriesNoMarker()
    {
        var endpoint = EndpointOf(typeof(TwoFactorController), nameof(TwoFactorController.StepUp));

        endpoint.Metadata.GetMetadata<RateLimitByNetworkAttribute>().Should().BeNull();
        RequiresAPerson(endpoint).Should().BeTrue("step-up requires a person, from its controller");
    }

    [Fact]
    public void TheLoginEndpoint_AllowsAnyone_SoItCountsOnTheNetwork()
    {
        EndpointOf(typeof(AuthController), nameof(AuthController.Login))
            .Metadata.GetMetadata<IAllowAnonymous>().Should().NotBeNull("I1 keys on this metadata");
    }

    /// <summary>
    /// S1: these find their person in the handler, from the sign-in session's cookie, so the
    /// endpoint does not say it requires one, and a bearer token chooses no bucket on them (I1). Of
    /// them, OI-326 PR D counts only the sign-out confirmation on the person a verified rate-limit
    /// identity names, through its token policy; delegation consent and organization setup are not
    /// among the five endpoints the owner named (row 483), and stay on the network.
    /// </summary>
    [Theory]
    [InlineData(nameof(AuthController.ConfirmEndSession))]
    [InlineData(nameof(AuthController.GetDelegationConsent))]
    [InlineData(nameof(AuthController.GrantDelegationConsent))]
    [InlineData(nameof(AuthController.GetOrganizationSetup))]
    [InlineData(nameof(AuthController.SetUpOrganization))]
    public void TheEndpointsThatFindTheirPersonInTheHandler_CountOnTheNetwork(string action)
    {
        var endpoint = EndpointOf(typeof(AuthController), action);

        endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>().Should().NotBeNull();
        RequiresAPerson(endpoint).Should().BeFalse("nothing on the endpoint requires a person, so the limiter counts its network");
    }
}
