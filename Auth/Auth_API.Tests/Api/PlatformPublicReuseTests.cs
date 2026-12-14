using System.Net;
using System.Reflection;
using Asp.Versioning;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Platform.GetBotDefenseConfig;
using Auth.Application.Features.Platform.GetPasswordPolicy;
using Auth_API.Modules.Administration.Controllers;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Auth_API.Tests.Api;

/// <summary>
/// The password policy and the bot check are the same for every caller and reused a minute,
/// like the branding. Read without an <c>Origin</c>, each 200 still declares that it differs by
/// <c>Origin</c>: the CORS middleware adds that only for a listed origin, and a shared cache
/// that kept the copy without it would hand browsers an answer they refuse.
/// </summary>
public class PlatformPublicReuseTests
{
    private static async Task<HttpResponseMessage> GetAsync(string path)
    {
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<GetPasswordPolicyQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PasswordPolicyDto
            {
                MinimumLength = 12,
                RequireUppercase = true,
                RequireLowercase = true,
                RequireDigit = true,
                RequireSpecialCharacter = false,
            });
        sender.Setup(s => s.Send(It.IsAny<GetBotDefenseConfigQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<BotDefenseConfigDto>)new BotDefenseConfigDto(BotDefenseMode.Off, null));

        using var host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddSingleton(sender.Object);
                    services.AddAuthorization();
                    services.AddControllers()
                        .ConfigureApplicationPartManager(parts =>
                        {
                            parts.ApplicationParts.Clear();
                            parts.FeatureProviders.Add(new PlatformControllerOnly());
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

        // No Origin and no credentials: a probe, a server-side read, someone opening the address.
        var response = await host.GetTestClient().GetAsync(path);
        await response.Content.LoadIntoBufferAsync();
        await host.StopAsync();
        return response;
    }

    [Theory]
    [InlineData("/api/v1/Platform/password-policy")]
    [InlineData("/api/v1/Platform/bot-defense")]
    public async Task Get_WithoutOrigin_IsReusedAMinute_AndDeclaresItDiffersByOrigin(string path)
    {
        var response = await GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        // Parenthesized: a bare ?. would skip the assertion when the header is absent.
        (response.Headers.CacheControl?.ToString()).Should().Be("public, max-age=60");
        response.Headers.Vary.Should().Contain("Origin",
            "the copy a shared cache keeps from a read without an Origin must not reach a browser that sends one");
    }

    private sealed class PlatformControllerOnly : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            feature.Controllers.Clear();
            feature.Controllers.Add(typeof(PlatformController).GetTypeInfo());
        }
    }
}
