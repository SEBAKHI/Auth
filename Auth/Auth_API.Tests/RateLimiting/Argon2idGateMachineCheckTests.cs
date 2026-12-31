using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Asp.Versioning;
using Auth.Application.Behaviors;
using Auth.Application.Configuration;
using Auth.Application.Features.ApiKeys.ValidateApiKey;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Services;
using Auth.Shared.Http.ErrorContract;
using Auth_API.Authorization;
using Auth_API.Common.Authentication;
using Auth_API.Common.Errors;
using Auth_API.Common.Middleware;
using Auth_API.Common.RateLimiting;
using Auth_API.Modules.MachineCredentialChecks.Controllers;
using Auth_API.Tests.Authentication.OidcUserInfo;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using Auth_Localization.Extensions;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using AppEntity = Auth.Domain.Entities.Application;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-329 T3 for an API key: the machine check of a key runs through the real MediatR pipeline, the real handler and
/// the real Argon2id gate, its one permit held and its queue full. The check is the rate limiter's own refusal (429,
/// <c>Http.RateLimited</c>, <c>Retry-After: 1</c>), the key is never hashed, and nothing of it is recorded; with the
/// gate free, the same request is checked.
/// </summary>
public sealed class Argon2idGateMachineCheckTests
{
    private const string AppCode = "SHOP";
    private const string Selector = "Sel3ctor0000000A";
    private const string ApiKeyPath = "/api/v1/app/machine/apikeys/validate";

    private readonly UserInfoTokens _tokens = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IApiKeyRepository> _apiKeys = new();
    private readonly Mock<IPasswordHasher> _hasher = new();
    private readonly AppEntity _application = TestHelpers.CreateApplication(code: AppCode);
    private readonly string _rawKey = ApiKeyFormat.Compose("production", Selector, new string('s', 32));

    [Fact]
    public async Task ApiKeyCheck_TheGateFull_IsTheLimitersRefusal_AndTheKeyIsNeverHashed()
    {
        await using var gate = await FullArgon2idGate.CreateAsync();
        using var host = await StartAsync(gate.Gate);
        using var client = host.GetTestClient();

        var refused = await PostAsync(client);

        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        refused.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        (await CodeAsync(refused)).Should().Be(TransportErrorCodes.RateLimited);
        refused.Headers.TryGetValues("Retry-After", out var wait).Should().BeTrue();
        wait!.Single().Should().Be("1");
        (await refused.Content.ReadAsStringAsync()).Should().NotContain(UserErrors.AccountLockedUntil(null).Code);
        _hasher.Verify(h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _apiKeys.Verify(r => r.GetActiveBySelectorAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never,
            "the handler never ran");
        _apiKeys.Verify(r => r.RecordUsageAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

        await gate.OpenAsync();
        (await PostAsync(client)).StatusCode.Should().Be(HttpStatusCode.OK, "with a permit free, the same key is checked");
        _hasher.Verify(h => h.VerifyPassword(_rawKey, "stored"), Times.Once);
    }

    private Task<HttpResponseMessage> PostAsync(HttpClient client)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, ApiKeyPath) { Content = JsonContent.Create(new { apiKey = _rawKey }) };
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", _tokens.Service.GenerateMachineAccessToken(AppCode, MachineClients.Scopes.All));
        return client.SendAsync(request);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private async Task<IHost> StartAsync(Argon2idGate gate)
    {
        var apiKey = TestHelpers.CreateApiKey(applicationId: _application.Id, keySelector: Selector, keyHash: "stored");
        _applications.Setup(r => r.GetByCodeAsync(AppCode, It.IsAny<CancellationToken>())).ReturnsAsync(_application);
        _apiKeys.Setup(r => r.GetActiveBySelectorAsync(Selector, It.IsAny<CancellationToken>())).ReturnsAsync(apiKey);
        _apiKeys.Setup(r => r.GetScopesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(["shop:orders:read"]);
        _hasher.Setup(h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>()))
            .Returns((string key, string hash) => key == _rawKey && hash == "stored");

        return await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddAuthLocalization();
                    services.AddLogging();
                    services.AddHttpContextAccessor();
                    services.AddTestClientAddressResolver();
                    services.AddSingleton(TestRefusalTally.New());
                    services.Configure<IdentityProviderSettings>(_ => { });
                    services.AddAuthSystemBearerSchemes(_tokens.Settings, _tokens.SigningKeys);
                    services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
                    services.AddScoped<IAuthorizationHandler, PermissionRequirementHandler>();
                    services.AddSingleton<IAuthorizationMiddlewareResultHandler, MfaForbiddenResultHandler>();
                    services.AddAuthorization();

                    // The pipeline as Program.cs builds it for this request: validation, then the gate, last.
                    services.AddMediatR(cfg =>
                    {
                        cfg.RegisterServicesFromAssemblyContaining<ValidateApiKeyQueryHandler>();
                        cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
                        cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(Argon2idGateBehavior<,>));
                    });
                    services.AddValidatorsFromAssemblyContaining<ValidateApiKeyQueryHandler>();
                    services.AddSingleton<IArgon2idGate>(gate);
                    services.AddSingleton(_ => new SignInSuccessWindows(() => 0, () => new FixedWindowBudget(20, 60)));
                    services.AddSingleton(_ => new PasskeyLookupAllowance(() => 0, () => new FixedWindowBudget(20, 60)));
                    services.AddScoped<SignInAttemptContext>();
                    services.AddScoped<CapacityRefusal>();
                    services.AddScoped<ICapacityRefusal>(provider => provider.GetRequiredService<CapacityRefusal>());

                    services.AddSingleton(_applications.Object);
                    services.AddSingleton(_apiKeys.Object);
                    services.AddSingleton(_hasher.Object);
                    services.AddSingleton(Mock.Of<ITokenBlacklistService>());
                    services.AddRateLimiter(options => options.AddPolicy(ApplicationReadClassificationMiddleware.CredentialCheckPolicyName,
                        _ => System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("unlimited")));

                    services.AddControllers(options => options.Filters.Add<SignInAllowanceResultFilter>(SignInAllowanceResultFilter.FilterOrder))
                        .AddApiErrorContract()
                        .ConfigureApplicationPartManager(parts =>
                        {
                            parts.ApplicationParts.Clear();
                            parts.FeatureProviders.Add(new TheMachineChecksOnly());
                        });
                    services.AddApiVersioning(options =>
                    {
                        options.DefaultApiVersion = new ApiVersion(1, 0);
                        options.AssumeDefaultVersionWhenUnspecified = true;
                        options.ReportApiVersions = true;
                        options.ApiVersionReader = new UrlSegmentApiVersionReader();
                    }).AddMvc();
                })
                .Configure(app =>
                {
                    app.UseAuthLocalization();
                    app.UseErrorContract();
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseMiddleware<ApplicationReadClassificationMiddleware>();
                    app.UseRateLimiter();
                    app.UseMiddleware<JwtBlacklistValidationMiddleware>();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapControllers());
                }))
            .StartAsync();
    }

    private sealed class TheMachineChecksOnly : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            feature.Controllers.Clear();
            feature.Controllers.Add(typeof(MachineCredentialChecksController).GetTypeInfo());
        }
    }
}
