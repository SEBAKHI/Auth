using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Asp.Versioning;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Security;
using Auth_API.Common;
using Auth_API.Common.Errors;
using Auth_API.Common.Filters;
using Auth_API.Common.FirstParty;
using Auth_API.Tests.Infrastructure;
using Auth_Localization.Extensions;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.StartedActs;

/// <summary>
/// OI-341 T1 and T2, on a real Kestrel server: the API's own controllers, the filter registered by the call
/// Program.cs makes, and a caller whose connection closes while the act is at work. An act saves, writes its
/// audit row and sends its message, each step with the token its action handed on; an exempt action stops.
/// </summary>
/// <remarks>
/// <para>
/// The act behind every action is a stand-in (<see cref="ActingSender"/>): these tests prove which token each action
/// hands on, not what each handler does with it.
/// </para>
/// <para>
/// A real server because the test server cancels in its own way: it ends the request the moment the client gives
/// up, where Kestrel finds out from the closed connection.
/// </para>
/// <para>Deliberate break, verified red: <see cref="StartedActFilter.Register"/> registering nothing.</para>
/// </remarks>
public sealed class StartedActOnARealServerTests : IAsyncLifetime
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private const string Id = "6f0a1c52-7a43-4d1f-9a55-0f1f6d1f0a01";
    private const string Other = "6f0a1c52-7a43-4d1f-9a55-0f1f6d1f0a02";
    private const string Form = "application/x-www-form-urlencoded";

    private readonly ActAtWork _act = new();
    private WebApplication _app = null!;
    private int _port;
    private Exception? _failure;

    public static TheoryData<string, string, string, string> Acts => new()
    {
        { "a role given to a person", "POST", $"/api/v1/users/{Id}/roles", $$"""{"roleId":"{{Other}}"}""" },
        { "a permission given to a role", "POST", $"/api/v1/roles/{Id}/permissions", $$"""{"permissionId":"{{Other}}"}""" },
        { "an account moved to the team", "PUT", $"/api/v1/users/{Id}/account-type", """{"accountType":"Team"}""" },
        { "the second factor turned off", "POST", "/api/v1/auth/2fa/disable", """{"code":"123456"}""" },
        { "the password removed", "POST", "/api/v1/auth/remove-password", "" },
        { "an application role in an organization", "POST", $"/api/v1/organizations/{Id}/members/{Other}/roles",
            $$"""{"applicationId":"{{Id}}","roleId":"{{Other}}"}""" },
    };

    /// <summary>Every exempt action (<see cref="StartedActGuardTests"/> holds the list by name).</summary>
    public static TheoryData<string, string, string> Exempt => new()
    {
        { "/api/v1/users/bulk", """{"people":[{"email":"a@example.com"}]}""", "application/json" },
        { "/api/v1/users/bulk/welcome", """{"people":[{"email":"a@example.com"}]}""", "application/json" },
        { $"/api/v1/roles/{Id}/users", $$"""{"userIds":["{{Other}}"]}""", "application/json" },
        { $"/api/v1/permissions/{Id}/users", $$"""{"userIds":["{{Other}}"]}""", "application/json" },
        { "/api/v1/audit-logs/export", """{"format":"csv"}""", "application/json" },
        { "/api/v1/app/machine/apikeys/validate", """{"apiKey":"any"}""", "application/json" },
        { "/api/v1/app/machine/webhookkeys/validate", """{"webhookKey":"any"}""", "application/json" },
        { "/api/v1/app/machine/tokens/introspect", "token=any", Form },
        { "/api/v1/auth/refresh", """{"refreshToken":"any"}""", "application/json" },
        { "/api/v1/auth/token", "grant_type=refresh_token&refresh_token=any", Form },
        { "/api/v1/auth/login", """{"email":"a@example.com","password":"any"}""", "application/json" },
        { "/api/v1/auth/2fa/verify", """{"challengeToken":"any","code":"123456"}""", "application/json" },
    };

    [Theory]
    [MemberData(nameof(Acts))]
    public async Task AnActWhoseCallerLeaves_IsSavedRecordedAndAnnounced(string act, string method, string path, string body)
    {
        await SendAndLeaveAsync(method, path, body, "application/json");

        var done = await _act.Ended.WaitAsync(Deadline);

        done.Should().Equal(["saved", "audit row", "message"], "{0} had started when its caller left", act);
    }

    [Theory]
    [MemberData(nameof(Exempt))]
    public async Task AnExemptAction_StillStopsWithItsCaller(string path, string body, string contentType)
    {
        await SendAndLeaveAsync("POST", path, body, contentType);

        (await _act.Ended.WaitAsync(Deadline)).Should().BeEmpty("{0} stops when its caller leaves", path);
    }

    /// <summary>A read has nothing to finish: it stops with its caller, as before.</summary>
    [Fact]
    public async Task ARead_StillStopsWithItsCaller()
    {
        await SendAndLeaveAsync("GET", $"/api/v1/users/{Id}", "", "application/json");

        (await _act.Ended.WaitAsync(Deadline)).Should().BeEmpty();
    }

    /// <summary>Sends one whole request, waits until its act is at work, then resets the connection.</summary>
    private async Task SendAndLeaveAsync(string method, string path, string body, string contentType)
    {
        using var caller = new TcpClient();
        await caller.ConnectAsync(IPAddress.Loopback, _port);
        var head = $"{method} {path} HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: {contentType}\r\n"
            + $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n";
        await caller.GetStream().WriteAsync(Encoding.UTF8.GetBytes(head + body));

        var first = await Task.WhenAny(_act.Started, ReadStatusLineAsync(caller)).WaitAsync(Deadline);
        if (first is Task<string?> answered)
        {
            Assert.Fail($"{method} {path} was answered before its act began: {await answered} {_failure}");
        }

        // A reset, not a goodbye: the caller is gone.
        caller.Client.LingerState = new LingerOption(true, 0);
        caller.Close();
    }

    private static async Task<string?> ReadStatusLineAsync(TcpClient caller)
    {
        try
        {
            using var reader = new StreamReader(caller.GetStream(), leaveOpen: true);
            return await reader.ReadLineAsync();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return null;
        }
    }

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        var services = builder.Services;
        services.AddRouting(options => options.SuppressCheckForUnhandledSecurityMetadata = true);
        services.AddTestClientAddressResolver();
        services.AddAuthLocalization();
        services.AddHttpContextAccessor();
        services.AddSingleton(_act);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(Mock.Of<IIdpSessionReader>());
        services.AddSingleton(Mock.Of<ICredentialRevocationService>());
        services.AddScoped<ISender, ActingSender>();
        services.Configure<IdentityProviderSettings>(settings => settings.FirstPartySpaOrigins = ["https://accounts.example.com"]);
        services.AddScoped<IFirstPartyOriginResolver>(provider =>
            FirstPartyOriginResolver.From(provider.GetRequiredService<IOptionsSnapshot<IdentityProviderSettings>>()));
        services.AddSingleton<IRefreshCredentialSource, BodyRefreshCredentialSource>();
        services.AddScoped<RefreshCredentialReader>();

        services.AddControllers(StartedActFilter.Register)
            .AddJsonOptions(options => ApiJsonOptions.Apply(options.JsonSerializerOptions))
            .AddApiErrorContract()
            .ConfigureApplicationPartManager(parts =>
            {
                parts.ApplicationParts.Clear();
                parts.ApplicationParts.Add(new AssemblyPart(typeof(StartedActFilter).Assembly));
            });
        services.AddApiVersioning(options =>
        {
            options.DefaultApiVersion = new ApiVersion(1, 0);
            options.AssumeDefaultVersionWhenUnspecified = true;
            options.ApiVersionReader = new UrlSegmentApiVersionReader();
        }).AddMvc();

        _app = builder.Build();
        _app.Use(async (context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("sub", Id), new Claim("sid", Other)], authenticationType: "test"));
            try
            {
                await next(context);
            }
            catch (Exception ex)
            {
                _failure = ex;
                throw;
            }
        });

        // Named here, so the authorization step the host adds by itself runs before any action is chosen: these
        // tests are about the act, not about who may ask for it.
        _app.UseRouting();
        _app.MapControllers();
        await _app.StartAsync();
        _port = new Uri(_app.Urls.Single()).Port;
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    /// <summary>What one request's act has done, for the test to wait on.</summary>
    private sealed class ActAtWork
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<IReadOnlyList<string>> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        /// <summary>The steps done, once the act has ended; empty when it stopped at the first.</summary>
        public Task<IReadOnlyList<string>> Ended => _ended.Task;

        public void Start() => _started.TrySetResult();

        public void End(IReadOnlyList<string> steps) => _ended.TrySetResult(steps);
    }

    /// <summary>
    /// The act behind every action: it waits until the server knows the caller has left, then takes its three steps
    /// with the token the action handed it, as a repository, an audit handler and a mail handler would.
    /// </summary>
    private sealed class ActingSender(ActAtWork act, IHttpContextAccessor accessor) : ISender
    {
        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            var left = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var _ = accessor.HttpContext!.RequestAborted.Register(left.SetResult);
            act.Start();
            var steps = new List<string>();
            try
            {
                await left.Task.WaitAsync(Deadline, CancellationToken.None);
                foreach (var step in new[] { "saved", "audit row", "message" })
                {
                    await Task.Delay(1, cancellationToken);
                    steps.Add(step);
                }
            }
            finally
            {
                act.End(steps);
            }

            return (TResponse)(dynamic)Error.NotFound("User.NotFound");
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest =>
            throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
