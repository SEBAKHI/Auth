using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Asp.Versioning;
using Auth.Application.Behaviors;
using Auth.Application.Features.Applications.DelegationActors;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Access;
using Auth.Shared.Http.ErrorContract;
using Auth_API.Authorization;
using Auth_API.Common;
using Auth_API.Common.Errors;
using Auth_API.Modules.ApplicationManagement.Controllers;
using Auth_API.Modules.AuditLog.EventHandlers;
using Auth_API.Tests.ErrorContract;
using Auth_API.Tests.Helpers;
using Auth_Localization.Extensions;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.ApplicationManagement.Delegation;

/// <summary>
/// OI-309, T2 and T3 over HTTP: <c>PUT …/delegation-actors/{actorId}/request-limit</c> and the GET
/// that reads it back, as a console meets them. The REAL controller, the real mediator with the
/// validation behaviour and the real handlers, the real permission policy and handler, the real
/// error contract and JSON options, and the real audit handlers over a recording audit store. The
/// pairs live in an in-memory store that keeps the repository's contract (an update never
/// inserts); its SQL is pinned in <see cref="DelegationRequestLimitSqlTests"/>.
/// </summary>
public sealed class DelegationRequestLimitEndpointTests : IAsyncLifetime
{
    private const string PermissionsHeader = "X-Test-Permissions";

    private readonly Application _target = TestHelpers.CreateApplication(code: "CRM", name: "CRM");
    private readonly Application _actor = TestHelpers.CreateApplication(code: "ASSISTANT", name: "Assistant");
    private readonly Application _closedActor = TestHelpers.CreateApplication(code: "HELPER", name: "Helper");
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IAuditLogRepository> _audit = new();
    private readonly List<AuditLog> _auditRows = [];
    private readonly InMemoryPairs _pairs;
    private IHost _host = null!;
    private HttpClient _client = null!;

    public DelegationRequestLimitEndpointTests()
    {
        _pairs = new InMemoryPairs(_actor, _closedActor);
        foreach (var application in new[] { _target, _actor, _closedActor })
        {
            _applications.Setup(r => r.GetByIdAsync(application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(application);
            _applications.Setup(r => r.GetByIdIncludingDeletedAsync(application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(application);
        }

        _audit.Setup(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()))
            .Callback<AuditLog, CancellationToken>((log, _) => _auditRows.Add(log))
            .Returns(Task.CompletedTask);
    }

    public async Task InitializeAsync()
    {
        _host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddAuthLocalization();
                    services.AddLogging();
                    services.AddAuthentication(HeaderCaller.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, HeaderCaller>(HeaderCaller.SchemeName, _ => { });
                    services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
                    services.AddScoped<IAuthorizationHandler, PermissionRequirementHandler>();
                    services.AddAuthorization();
                    services.AddMediatR(cfg =>
                    {
                        cfg.RegisterServicesFromAssemblyContaining<SetDelegationRequestLimitCommandHandler>();
                        cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
                    });
                    services.AddValidatorsFromAssemblyContaining<SetDelegationRequestLimitCommandValidator>();
                    services.AddTransient<INotificationHandler<ApplicationDelegationRequestLimitChangedEvent>, ApplicationDelegationRequestLimitChangedAuditEventHandler>();
                    services.AddTransient<INotificationHandler<ApplicationDelegationOpenedEvent>, ApplicationDelegationOpenedAuditEventHandler>();
                    services.AddTransient<INotificationHandler<ApplicationDelegationClosedEvent>, ApplicationDelegationClosedAuditEventHandler>();
                    services.AddSingleton(_applications.Object);
                    services.AddSingleton<IApplicationDelegationGrantRepository>(_pairs);
                    services.AddSingleton(_audit.Object);
                    services.AddSingleton(TimeProvider.System);
                    services.AddControllers()
                        .AddJsonOptions(options => ApiJsonOptions.Apply(options.JsonSerializerOptions))
                        .AddApiErrorContract()
                        .ConfigureApplicationPartManager(parts =>
                        {
                            parts.ApplicationParts.Clear();
                            parts.FeatureProviders.Add(new DelegationActorsControllerOnly());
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
                    app.UseAuthLocalization();
                    app.UseErrorContract();
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapControllers());
                }))
            .StartAsync();

        _client = _host.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
    }

    #region Helpers

    private string ActorsPath => $"/api/v1/applications/{_target.Id}/delegation-actors";

    private string LimitPath(Guid? actorId = null, Guid? targetId = null) =>
        $"/api/v1/applications/{targetId ?? _target.Id}/delegation-actors/{actorId ?? _actor.Id}/request-limit";

    private static HttpRequestMessage Request(HttpMethod method, string path, string? json, params string[] permissions)
    {
        var request = new HttpRequestMessage(method, path);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        request.Headers.Add(PermissionsHeader, string.Join(' ', permissions));
        return request;
    }

    private Task<HttpResponseMessage> PutLimit(string? json, Guid? actorId = null, Guid? targetId = null) =>
        _client.SendAsync(Request(HttpMethod.Put, LimitPath(actorId, targetId), json, PermissionCodes.Applications.Update));

    private Task<ProblemResponse> PutLimitProblem(string? json, Guid? actorId = null, Guid? targetId = null, string permission = PermissionCodes.Applications.Update) =>
        ProblemResponse.ReadAsync(_client, Request(HttpMethod.Put, LimitPath(actorId, targetId), json, permission));

    private async Task<JsonElement> ActorRow(Guid actorId)
    {
        using var response = await _client.SendAsync(Request(HttpMethod.Get, ActorsPath, null, PermissionCodes.Applications.Read));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var rows = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
        return rows.EnumerateArray().Single(row => row.GetProperty("applicationId").GetGuid() == actorId);
    }

    private async Task Open(Guid actorId)
    {
        using var response = await _client.SendAsync(
            Request(HttpMethod.Put, $"{ActorsPath}/{actorId}", null, PermissionCodes.Applications.Update));
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private IEnumerable<AuditLog> LimitRows =>
        _auditRows.Where(row => row.Action == AuditActions.ApplicationDelegationRequestLimitChanged);

    #endregion

    // ===== T11 through the endpoint: a pair opens at 60, and the GET says so =====

    [Fact]
    public async Task OpeningAPair_ReadsBackSixty_AndTheOpenedAuditRowNamesIt()
    {
        await Open(_actor.Id);

        (await ActorRow(_actor.Id)).GetProperty("requestsPerMinutePerPerson").GetInt32().Should().Be(60);
        var opened = _auditRows.Should().ContainSingle(row => row.Action == AuditActions.ApplicationDelegationOpened).Subject;
        JsonDocument.Parse(opened.AdditionalData!).RootElement.GetProperty("requestsPerMinutePerPerson").GetInt32().Should().Be(60);
    }

    [Fact]
    public async Task OpeningAnOpenPairAgain_KeepsTheLimitAnAdministratorSet()
    {
        await Open(_actor.Id);
        (await PutLimit("""{ "requestsPerMinutePerPerson": 7 }""")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await Open(_actor.Id);

        (await ActorRow(_actor.Id)).GetProperty("requestsPerMinutePerPerson").GetInt32().Should().Be(7);
    }

    // ===== T2 =====

    [Fact]
    public async Task SettingALimit_Answers204_AndTheGetReadsItBack_WithOneAuditRow()
    {
        await Open(_actor.Id);

        using var response = await PutLimit("""{ "requestsPerMinutePerPerson": 3 }""");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ActorRow(_actor.Id)).GetProperty("requestsPerMinutePerPerson").GetInt32().Should().Be(3);
        var row = LimitRows.Should().ContainSingle().Subject;
        var details = JsonDocument.Parse(row.AdditionalData!).RootElement;
        details.GetProperty("requestsPerMinutePerPersonBefore").GetInt32().Should().Be(60);
        details.GetProperty("requestsPerMinutePerPersonAfter").GetInt32().Should().Be(3);
        row.PerformedBy.Should().Be(HeaderCaller.UserId);
    }

    [Fact]
    public async Task ANumberWrittenAsAString_IsReadAsThatNumber()
    {
        // The API's JSON options read numbers from strings (the web defaults), which is why the
        // generated schema types the member number | string. Pinned, so a change is a decision.
        await Open(_actor.Id);

        (await PutLimit("""{ "requestsPerMinutePerPerson": "9" }""")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        _pairs.LimitOf(_actor.Id).Should().Be(9);
    }

    [Fact]
    public async Task Null_RemovesTheLimit_AndTheGetHasNone()
    {
        await Open(_actor.Id);

        (await PutLimit("""{ "requestsPerMinutePerPerson": null }""")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // The API writes no member for null (ApiJsonOptions): absent reads as no limit.
        (await ActorRow(_actor.Id)).TryGetProperty("requestsPerMinutePerPerson", out _).Should().BeFalse();
        _pairs.LimitOf(_actor.Id).Should().BeNull();
        var details = JsonDocument.Parse(LimitRows.Single().AdditionalData!).RootElement;
        details.GetProperty("requestsPerMinutePerPersonBefore").GetInt32().Should().Be(60);
        details.GetProperty("requestsPerMinutePerPersonAfter").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task TheSameValueAgain_Answers204_AndWritesNoAuditRow()
    {
        await Open(_actor.Id);
        (await PutLimit("""{ "requestsPerMinutePerPerson": 5 }""")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await PutLimit("""{ "requestsPerMinutePerPerson": 5 }""")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        LimitRows.Should().ContainSingle("only the first PUT changed anything");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("100001")]
    public async Task AnOutOfRangeLimit_Is400_WithDelegationRequestLimitInvalid_AndNothingChanges(string limit)
    {
        await Open(_actor.Id);

        var problem = await PutLimitProblem($$"""{ "requestsPerMinutePerPerson": {{limit}} }""");

        problem.AssertContract(HttpStatusCode.BadRequest, "Application.DelegationRequestLimitInvalid");
        _pairs.LimitOf(_actor.Id).Should().Be(60);
        LimitRows.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "somethingElse": 3 }""")]
    [InlineData("""{ "RequestsPerMinute": 3 }""")]
    public async Task ABodyThatDoesNotNameTheLimit_Is400_WithItsCatalogCode_NeverReadAsNoLimit(string body)
    {
        await Open(_actor.Id);

        var problem = await PutLimitProblem(body);

        // The validator's rule (ADR 0001: requiredness is a rule with a catalog code).
        problem.AssertContract(HttpStatusCode.BadRequest, "Application.DelegationRequestLimitInvalid");
        _pairs.LimitOf(_actor.Id).Should().Be(60, "a missing member never removes the limit");
        LimitRows.Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("""{ "requestsPerMinutePerPerson": 2.5 }""")]
    [InlineData("""{ "requestsPerMinutePerPerson": 1e3 }""")]
    [InlineData("""{ "requestsPerMinutePerPerson": 3000000000 }""")]
    [InlineData("""{ "requestsPerMinutePerPerson": true }""")]
    public async Task AnEmptyOrMalformedBody_Is400_HttpBadRequest(string body)
    {
        await Open(_actor.Id);

        var problem = await PutLimitProblem(body);

        problem.AssertContract(HttpStatusCode.BadRequest, TransportErrorCodes.BadRequest);
        _pairs.LimitOf(_actor.Id).Should().Be(60);
        LimitRows.Should().BeEmpty();
    }

    [Fact]
    public async Task NoContentAtAll_IsRefused_NeverReadAsNoLimit()
    {
        await Open(_actor.Id);

        var problem = await PutLimitProblem(json: null);

        // No body and no media type: the house pipeline's own answer is 415, before any binding.
        // An empty JSON body is 400 (the theory above). Either way nothing is read as "no limit".
        problem.AssertContract(HttpStatusCode.UnsupportedMediaType, TransportErrorCodes.UnsupportedMediaType);
        _pairs.LimitOf(_actor.Id).Should().Be(60);
        LimitRows.Should().BeEmpty();
    }

    [Fact]
    public async Task APairThatIsNotOpen_Is409_DelegationNotOpen_AndStaysClosed()
    {
        var problem = await PutLimitProblem("""{ "requestsPerMinutePerPerson": 3 }""", actorId: _closedActor.Id);

        problem.AssertContract(HttpStatusCode.Conflict, "Application.DelegationNotOpen");
        _pairs.IsOpen(_closedActor.Id).Should().BeFalse("a limit never opens a pair");
        (await ActorRow(_closedActor.Id)).GetProperty("isOpen").GetBoolean().Should().BeFalse();
        _auditRows.Should().BeEmpty();
    }

    [Fact]
    public async Task APairClosedAfterItsPageWasRead_Is409_AndStaysClosed()
    {
        await Open(_actor.Id);
        using (var closed = await _client.SendAsync(
                   Request(HttpMethod.Delete, $"{ActorsPath}/{_actor.Id}", null, PermissionCodes.Applications.Update)))
        {
            closed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        var problem = await PutLimitProblem("""{ "requestsPerMinutePerPerson": 3 }""");

        problem.AssertContract(HttpStatusCode.Conflict, "Application.DelegationNotOpen");
        _pairs.IsOpen(_actor.Id).Should().BeFalse();
    }

    [Fact]
    public async Task AnUnknownApplication_Is404()
    {
        var problem = await PutLimitProblem("""{ "requestsPerMinutePerPerson": 3 }""", targetId: Guid.NewGuid());

        problem.AssertContract(HttpStatusCode.NotFound, "Application.NotFound");
    }

    [Fact]
    public async Task ReadPermissionAlone_Is403_AndNothingChanges()
    {
        await Open(_actor.Id);

        var problem = await PutLimitProblem("""{ "requestsPerMinutePerPerson": 3 }""", permission: PermissionCodes.Applications.Read);

        problem.Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _pairs.LimitOf(_actor.Id).Should().Be(60);
        LimitRows.Should().BeEmpty();
    }

    #region Host

    /// <summary>
    /// A signed-in caller whose permissions are the header's: the real permission handler reads
    /// them from the <c>permissions</c> claims, as it reads a platform token's.
    /// </summary>
    private sealed class HeaderCaller(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "HeaderCaller";
        public static readonly Guid UserId = Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff");

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var claims = new List<Claim> { new(JwtClaimNames.Subject, UserId.ToString()) };
            claims.AddRange(Request.Headers[PermissionsHeader].ToString()
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(permission => new Claim(JwtClaimNames.Permissions, permission)));
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName)));
        }
    }

    private sealed class DelegationActorsControllerOnly : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            feature.Controllers.Clear();
            feature.Controllers.Add(typeof(ApplicationDelegationActorsController).GetTypeInfo());
        }
    }

    /// <summary>
    /// The pairs, with the repository's contract: an insert only while absent, an update of an
    /// open pair only (never an insert), and a read-back of before and after.
    /// </summary>
    private sealed class InMemoryPairs(params Application[] actors) : IApplicationDelegationGrantRepository
    {
        private readonly Dictionary<Guid, int?> _open = [];

        public int? LimitOf(Guid actorId) => _open[actorId];

        public bool IsOpen(Guid actorId) => _open.ContainsKey(actorId);

        public Task<IReadOnlyList<DelegationActorRow>> ListActorsAsync(Guid targetApplicationId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DelegationActorRow>>(actors
                .Select(actor => new DelegationActorRow
                {
                    ApplicationId = actor.Id,
                    Code = actor.Code,
                    Name = actor.Name,
                    IsOpen = _open.ContainsKey(actor.Id),
                    IsActor = true,
                    RequestsPerMinutePerPerson = _open.GetValueOrDefault(actor.Id),
                })
                .ToList());

        public Task<string?> FindActorCodeAsync(Guid actorApplicationId, CancellationToken cancellationToken) =>
            Task.FromResult(actors.SingleOrDefault(actor => actor.Id == actorApplicationId)?.Code);

        public Task<IReadOnlyList<DelegationTargetRow>> ListTargetsForUserAsync(
            Guid actorApplicationId, Guid userId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> TryAddAsync(ApplicationDelegationGrant grant, CancellationToken cancellationToken) =>
            Task.FromResult(_open.TryAdd(grant.ActorApplicationId, grant.RequestsPerMinutePerPerson));

        public Task<bool> TryRemoveAsync(Guid targetApplicationId, Guid actorApplicationId, CancellationToken cancellationToken) =>
            Task.FromResult(_open.Remove(actorApplicationId));

        public Task<DelegationRequestLimitChange?> TrySetRequestLimitAsync(
            Guid targetApplicationId, Guid actorApplicationId, int? requestsPerMinutePerPerson, CancellationToken cancellationToken)
        {
            if (!_open.TryGetValue(actorApplicationId, out var before))
            {
                return Task.FromResult<DelegationRequestLimitChange?>(null);
            }

            _open[actorApplicationId] = requestsPerMinutePerPerson;
            return Task.FromResult<DelegationRequestLimitChange?>(
                new DelegationRequestLimitChange { Before = before, After = requestsPerMinutePerPerson });
        }

        public Task<bool> ExistsAsync(Guid targetApplicationId, Guid actorApplicationId, CancellationToken cancellationToken) =>
            Task.FromResult(_open.ContainsKey(actorApplicationId));

        public Task<DelegationPairRow?> FindOpenPairAsync(Guid targetApplicationId, Guid actorApplicationId, CancellationToken cancellationToken) =>
            Task.FromResult(_open.TryGetValue(actorApplicationId, out var limit)
                ? new DelegationPairRow { RequestsPerMinutePerPerson = limit }
                : null);
    }

    #endregion
}
