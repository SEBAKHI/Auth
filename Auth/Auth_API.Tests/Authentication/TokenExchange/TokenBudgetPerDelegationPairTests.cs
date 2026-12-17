using System.Net;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.ClassifyTokenClient;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Infrastructure.Authentication;
using Auth.Shared.RateLimiting;
using Auth_API.Common;
using Auth_API.Common.Middleware;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Authentication.ClientCredentials;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using AppEntity = Auth.Domain.Entities.Application;

namespace Auth_API.Tests.Authentication.TokenExchange;

/// <summary>
/// OI-293 Part 3, the limiter: a token exchange counts on the budget of its pair (actor, target)
/// when its first <c>audience</c> names an application open to the actor, and otherwise on the
/// actor's one budget of exchanges nobody opened, never on the budget its application's own
/// sign-ins count on (owner decision 2026-12-05). Built as <see cref="TokenBudgetPerApplicationTests"/> builds its host: the real
/// <see cref="TokenClientClassificationMiddleware"/>, the real classifier behind a real mediator, the
/// real <see cref="ClientAuthenticator"/> with real ES256 assertions of a delegation key, and the
/// "token" policy partitioned by the real <see cref="TokenRequestClass"/> as Program.cs partitions it.
/// The endpoint stands in for the grants: it authenticates the client after the limiter, with a
/// delegation key for a token exchange and the same application's sign-in key for a refresh. The key, jti, application and pair tables are stubs.
/// </summary>
public sealed class TokenBudgetPerDelegationPairTests : IAsyncLifetime
{
    private const string TokenPath = "/api/v1/auth/token";
    private const string Server = "203.0.113.7";
    private const int PerAddress = 3;
    private const int PerApplication = 6;

    private readonly MachineCredentials _delegationKey = new();
    private readonly MachineCredentials _signInKey = new();
    private readonly Guid _actorId = Guid.NewGuid();
    private readonly AppEntity _crm = TestHelpers.CreateApplication(code: "CRM");
    private readonly AppEntity _erp = TestHelpers.CreateApplication(code: "ERP");
    private readonly AppEntity _closed = TestHelpers.CreateApplication(code: "CLOSED");
    private readonly Mock<IApplicationMachineKeyRepository> _keys = new();
    private readonly Mock<IClientAssertionJtiStore> _jtis = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IApplicationDelegationGrantRepository> _pairs = new();
    private IHost _host = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _keys.Setup(r => r.GetActiveByKidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string kid, CancellationToken _) =>
                kid == _delegationKey.Kid ? Key(_delegationKey, MachineKeyPurpose.Delegation)
                : kid == _signInKey.Kid ? Key(_signInKey, MachineKeyPurpose.SignIn)
                : null);
        _keys.Setup(r => r.RecordUsageAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var spent = new HashSet<string>();
        _jtis.Setup(s => s.IsSpentAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, string jti, CancellationToken _) => { lock (spent) { return spent.Contains(jti); } });
        _jtis.Setup(s => s.TryConsumeAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, string jti, DateTime _, CancellationToken _) => { lock (spent) { return spent.Add(jti); } });
        foreach (var application in new[] { _crm, _erp, _closed })
        {
            _applications.Setup(r => r.GetByCodeAsync(application.Code, It.IsAny<CancellationToken>())).ReturnsAsync(application);
        }

        _pairs.Setup(r => r.ExistsAsync(_crm.Id, _actorId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _pairs.Setup(r => r.ExistsAsync(_erp.Id, _actorId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _pairs.Setup(r => r.ExistsAsync(_closed.Id, _actorId, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        _host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddTestClientAddressResolver();
                    services.AddRouting();
                    services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblyContaining<ClassifyTokenClientQueryHandler>());
                    services.AddSingleton(_keys.Object);
                    services.AddSingleton(_jtis.Object);
                    services.AddSingleton(_applications.Object);
                    services.AddSingleton(_pairs.Object);
                    services.AddSingleton<IClientAssertionVerifier>(new ClientAssertionVerifier(TimeProvider.System));
                    services.AddSingleton<Microsoft.Extensions.Options.IOptionsSnapshot<JwtSettings>>(TestHelpers.CreateOptions(new JwtSettings { Issuer = MachineCredentials.Issuer }));
                    services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
                    services.AddScoped<IClientAuthenticator, ClientAuthenticator>();
                    services.AddSingleton(_ => new TokenAssertionFailureBudget(() => 1, () => new FixedWindowBudget(PerAddress, 3600)));
                    services.AddSingleton(new TokenAssertionSightings(TimeProvider.System));
                    services.AddRateLimiter(options =>
                    {
                        var wide = new RateLimitWideLayer();

                        // As Program.cs registers it.
                        options.AddPolicy("token", httpContext =>
                            TokenRequestClass.Of(httpContext).Partition(
                                1,
                                RateLimitAddress.Parse(httpContext.ResolveClientAddress().Address),
                                wide,
                                "token",
                                perAddress: () => new FixedWindowBudget(PerAddress, 3600),
                                perApplication: () => new FixedWindowBudget(PerApplication, 3600)));
                        options.OnRejected = (context, _) =>
                        {
                            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                            return ValueTask.CompletedTask;
                        };
                    });
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseMiddleware<TokenClientClassificationMiddleware>();
                    app.UseRateLimiter();
                    app.UseEndpoints(endpoints => endpoints
                        .MapPost(TokenPath, TheGrant)
                        .WithMetadata(new ClassifiesTokenClientAttribute())
                        .RequireRateLimiting("token"));
                }))
            .StartAsync();
        _client = _host.GetTestClient();
    }

    /// <summary>A key of the one application this host knows, the actor.</summary>
    private MachineKeyCredential Key(MachineCredentials key, MachineKeyPurpose purpose) => new(new ApplicationMachineKey(
        Guid.NewGuid(), _actorId, key.Kid, null, MachineClients.SigningAlgorithm,
        key.PublicKey.PublicKeyJwk, DateTime.UtcNow.AddDays(-1), Guid.NewGuid(), null, null, null, null,
        purpose), MachineCredentials.ClientId);

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
        _delegationKey.Dispose();
        _signInKey.Dispose();
    }

    /// <summary>What the grants do with the assertion, after the limiter: authenticate with the purpose they require.</summary>
    private static async Task<IResult> TheGrant(HttpContext context, IClientAuthenticator authenticator)
    {
        var form = await context.Request.ReadFormAsync();
        var purpose = form["grant_type"] == TokenExchangeGrant.GrantType ? MachineKeyPurpose.Delegation : MachineKeyPurpose.SignIn;
        var authenticated = await authenticator.AuthenticateAsync(
            new ClientAssertionRequest(form["client_assertion_type"], form["client_assertion"], null, context.ResolveClientAddress().Address),
            purpose, CancellationToken.None);
        return authenticated.IsError ? Results.BadRequest() : Results.Ok();
    }

    private Task<HttpResponseMessage> ExchangeAsync(string audience)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, TokenPath)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = TokenExchangeGrant.GrantType,
                ["client_assertion_type"] = ClientAuthenticator.JwtBearerAssertionType,
                ["client_assertion"] = _delegationKey.Assertion(),
                ["subject_token"] = "subject.token.value",
                ["subject_token_type"] = TokenExchangeGrant.AccessTokenType,
                ["audience"] = audience,
            })
        };
        request.ForwardedFor(Server);
        return _client.SendAsync(request);
    }

    /// <summary>The same application's own server renewing one of its people's sign-ins, with its sign-in key.</summary>
    private Task<HttpResponseMessage> RefreshAsync()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, TokenPath)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = "r",
                ["client_assertion_type"] = ClientAuthenticator.JwtBearerAssertionType,
                ["client_assertion"] = _signInKey.Assertion(),
            })
        };
        request.ForwardedFor(Server);
        return _client.SendAsync(request);
    }

    [Fact]
    public async Task ExhaustingOneTargetsBudget_DoesNotRefuseTheActorsExchangesForAnother()
    {
        for (var i = 0; i < PerApplication; i++)
        {
            (await ExchangeAsync("CRM")).StatusCode.Should().Be(HttpStatusCode.OK,
                "exchange {0} into CRM is within that pair's budget, though past the address's {1}", i + 1, PerAddress);
        }

        (await ExchangeAsync("CRM")).StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "the pair's own budget still binds");

        for (var i = 0; i < PerApplication; i++)
        {
            (await ExchangeAsync("ERP")).StatusCode.Should().Be(HttpStatusCode.OK, "ERP's pair has its own budget");
        }
    }

    [Fact]
    public async Task RandomAudiences_ShareOneBudget_AndOpenNone()
    {
        for (var i = 0; i < PerApplication; i++)
        {
            (await ExchangeAsync($"RANDOM-{i}")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await ExchangeAsync("RANDOM-NEXT")).StatusCode.Should().Be(HttpStatusCode.TooManyRequests,
            "every audience nobody opened shares the actor's one budget of such exchanges");
        (await ExchangeAsync("CRM")).StatusCode.Should().Be(HttpStatusCode.OK, "an open pair's budget is untouched");
    }

    [Fact]
    public async Task RandomAudiences_NeverSpendTheBudgetTheApplicationsOwnSignInsCountOn()
    {
        // Owner decision 2026-12-05: whoever holds the delegation key alone, with no person's
        // token, sends such exchanges at will; they must not get the application's own people
        // refused.
        for (var i = 0; i <= PerApplication; i++)
        {
            await ExchangeAsync($"RANDOM-{i}");
        }

        for (var i = 0; i < PerApplication; i++)
        {
            (await RefreshAsync()).StatusCode.Should().Be(HttpStatusCode.OK,
                "renewal {0} counts on the application's own budget, which no exchange touched", i + 1);
        }
    }

    [Fact]
    public async Task AClosedTarget_SharesOneBudgetWithTheRandomAudiences()
    {
        for (var i = 0; i < PerApplication / 2; i++)
        {
            (await ExchangeAsync("CLOSED")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await ExchangeAsync($"RANDOM-{i}")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await ExchangeAsync("CLOSED")).StatusCode.Should().Be(HttpStatusCode.TooManyRequests,
            "a closed target and a random audience share the actor's one budget of exchanges nobody opened");
    }

    [Fact]
    public void ThePairsPartitionKey_IsTheActorsKeyWithTheTarget_SpelledNoAddressCanSpell()
    {
        var actor = Guid.NewGuid();
        var target = Guid.NewGuid();

        using var wide = new RateLimitWideLayer();
        var address = RateLimitAddress.Parse("203.0.113.7");

        var partition = TokenRequestClass.ForDelegation(actor, target).Partition(
            7, address, wide, "token", () => new FixedWindowBudget(1, 60), () => new FixedWindowBudget(2, 60));

        partition.PartitionKey.Should().Be($"v7|app|{actor:N}|{target:N}");
        TokenRequestClass.ForDelegation(actor, null).Partition(7, address, wide, "token", () => new FixedWindowBudget(1, 60), () => new FixedWindowBudget(2, 60))
            .PartitionKey.Should().Be($"v7|app|{actor:N}|unpaired", "exchanges nobody opened have their own key");
        TokenRequestClass.ForApplication(actor).Partition(7, address, wide, "token", () => new FixedWindowBudget(1, 60), () => new FixedWindowBudget(2, 60))
            .PartitionKey.Should().Be($"v7|app|{actor:N}", "the actor's own key is unchanged");
    }
}
