using Asp.Versioning;
using Auth_API.Modules.Authentication.Controllers;
using Auth_API.Modules.UserManagement.Controllers;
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
using System.Reflection;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// T-A5 on the endpoints MVC really builds: the list Program.cs keeps is read from the
/// <see cref="ControllerActionDescriptor"/> MVC puts in each endpoint's metadata, and the
/// authorization metadata the subject reads is the one MVC puts there. Endpoints are only
/// enumerated, never invoked, so no controller dependency is needed.
/// </summary>
public sealed class RateLimitSubjectMvcMetadataTests : IAsyncLifetime
{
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
                        parts.FeatureProviders.Add(new Only(typeof(UsersController), typeof(TwoFactorController), typeof(AuthController)));
                    });
                    services.AddApiVersioning(options =>
                    {
                        options.DefaultApiVersion = new ApiVersion(1, 0);
                        options.AssumeDefaultVersionWhenUnspecified = true;
                        options.ApiVersionReader = new UrlSegmentApiVersionReader();
                    }).AddMvc();
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints => endpoints.MapControllers());
                }))
            .StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _host.StopAsync();
        _host.Dispose();
    }

    /// <summary>The predicate Program.cs builds over its list, applied to an MVC endpoint.</summary>
    private static readonly HashSet<(Type Controller, string Action)> MailsAnotherAddress =
    [
        (typeof(UsersController), nameof(UsersController.SendPasswordReset)),
        (typeof(UsersController), nameof(UsersController.ResetTwoFactor))
    ];

    private static bool CountsOnAddress(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action
        && MailsAnotherAddress.Contains((action.ControllerTypeInfo.AsType(), action.MethodInfo.Name));

    private Endpoint EndpointOf(Type controller, string action) =>
        _host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Single(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } descriptor
                && descriptor.ControllerTypeInfo.AsType() == controller
                && descriptor.MethodInfo.Name == action);

    [Theory]
    [InlineData(nameof(UsersController.SendPasswordReset))]
    [InlineData(nameof(UsersController.ResetTwoFactor))]
    public void TheListedActions_AreRecognisedOnTheirRealEndpoints(string action)
    {
        var endpoint = EndpointOf(typeof(UsersController), action);

        CountsOnAddress(endpoint).Should().BeTrue("MVC puts the action's descriptor in its endpoint's metadata");
        endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("login");
        endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Should().NotBeEmpty("a signed-in action: without the list it would count per person");
    }

    [Fact]
    public void AnUnlistedSignedInAction_IsNotRecognised()
    {
        var endpoint = EndpointOf(typeof(TwoFactorController), nameof(TwoFactorController.StepUp));

        CountsOnAddress(endpoint).Should().BeFalse();
        endpoint.Metadata.GetMetadata<IAllowAnonymous>().Should().BeNull();
        endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Should().NotBeEmpty("step-up requires a person, from its controller");
    }

    [Fact]
    public void TheLoginEndpoint_AllowsAnyone_SoItCountsOnTheNetwork()
    {
        EndpointOf(typeof(AuthController), nameof(AuthController.Login))
            .Metadata.GetMetadata<IAllowAnonymous>().Should().NotBeNull("I1 keys on this metadata");
    }

    private sealed class Only(params Type[] controllers) : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            feature.Controllers.Clear();
            foreach (var controller in controllers)
            {
                feature.Controllers.Add(controller.GetTypeInfo());
            }
        }
    }
}
