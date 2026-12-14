using System.Net;
using System.Reflection;
using System.Text.Json;
using Asp.Versioning;
using Auth.Application.Features.Applications.GetPublicBranding;
using Auth.Domain.Errors;
using Auth_API.Modules.ApplicationManagement.Controllers;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Auth_API.Tests.ApplicationManagement;

/// <summary>
/// OI-325: <c>GET /applications/{code}/public-branding</c> is the same for every visitor and is
/// read by the application's sign-in pages and on every page that shows its account bar, so a
/// browser may reuse a 200 for a minute. A 404 is not kept: an application switched on a moment
/// ago must show at once. Read off the real controller's response, as a browser receives it.
/// </summary>
public class PublicBrandingCacheHeaderTests
{
    private const string Code = "SHOP";

    private static async Task<HttpResponseMessage> GetPublicBrandingAsync(ErrorOr<PublicBrandingDto> answer)
    {
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<GetPublicBrandingQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(answer);

        using var host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddSingleton(sender.Object);
                    services.AddAuthorization();
                    services.AddControllers()
                        .AddJsonOptions(options => options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase)
                        .ConfigureApplicationPartManager(parts =>
                        {
                            parts.ApplicationParts.Clear();
                            parts.FeatureProviders.Add(new ApplicationsControllerOnly());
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
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapControllers());
                }))
            .StartAsync();

        // No credentials of any kind: the sign-in pages and the account bar ask anonymously.
        var response = await host.GetTestClient().GetAsync($"/api/v1/applications/{Code}/public-branding");
        await response.Content.LoadIntoBufferAsync();
        await host.StopAsync();
        return response;
    }

    [Fact]
    public async Task GetPublicBranding_Found_MayBeReusedForAMinute()
    {
        var response = await GetPublicBrandingAsync(new PublicBrandingDto { Name = "Shop" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        // Parenthesized: a bare ?. would skip the assertion when the header is absent.
        (response.Headers.CacheControl?.ToString()).Should().Be("public, max-age=60",
            "the same for every visitor, so an administrator's change reaches the next visitor within the minute");
        response.Headers.Vary.Should().Contain("Origin",
            "read without an Origin, the copy a shared cache keeps must not reach a browser that sends one");
    }

    [Fact]
    public async Task GetPublicBranding_NotFound_IsNotKept()
    {
        var response = await GetPublicBrandingAsync(ApplicationErrors.NotFoundByCode(Code));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Headers.CacheControl.Should().BeNull(
            "an application switched on a moment ago must show at once, and a passing failure must not last a minute");
    }

    private sealed class ApplicationsControllerOnly : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            feature.Controllers.Clear();
            feature.Controllers.Add(typeof(ApplicationsController).GetTypeInfo());
        }
    }
}
