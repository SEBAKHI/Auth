using System.Net;
using System.Text;
using System.Threading.RateLimiting;
using Auth.Application.Behaviors;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.ChangePassword;
using Auth.Application.Features.Authentication.Login;
using Auth.Application.Features.Authentication.SignInWithNewPassword;
using Auth.Application.Features.Authentication.VerifyTwoFactorLogin;
using Auth.Application.Configuration;
using Auth.Domain.Errors;
using Auth.Shared.Http;
using Auth.Shared.Http.ErrorContract;
using Auth.Shared.RateLimiting;
using Auth_API.Common;
using Auth_API.Common.Errors;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Authentication.FirstParty;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-329 T3 and T4 on the REAL controllers: a request the Argon2id gate refuses is the rate limiter's own refusal (429,
/// <c>Http.RateLimited</c>, <c>Retry-After: 1</c>, one rejection line naming <c>argon2id</c>), its placeholder never
/// reaches the client, its handler never runs, and a sign-in attempt refused so gives its place back uncounted. The
/// gate is real, its one permit held and its queue full; the mediator stands in for the handlers behind the real
/// behavior, which a container builds for each request as the API's does: by the request's marker.
/// </summary>
/// <remarks>
/// Deliberate breaks, verified red: the refusal keeping the sign-in's place as a failure; a wait other than one second;
/// a caller who leaves while waiting keeping its place as a failure.
/// </remarks>
public sealed class Argon2idGateEndpointTests
{
    private const string Login = "/api/v1/Auth/login";
    private const string TwoFactorVerify = "/api/v1/auth/2fa/verify";
    private const string ChangePassword = "/api/v1/Auth/change-password";
    private const string SignInWithNewPassword = "/api/v1/Auth/change-password/sign-in";
    private const string Network = "203.0.113.7";

    /// <summary>What a wrong password answers.</summary>
    private static readonly HttpStatusCode Failed = (HttpStatusCode)ErrorStatusMap.ToStatusCode(UserErrors.InvalidCredentials);

    private int _handled;

    [Fact]
    public async Task Login_TheGateFull_IsTheLimitersRefusal_AndItsHandlerNeverRuns()
    {
        await using var gate = await FullArgon2idGate.CreateAsync();
        await using var host = await StartAsync(gate.Gate);

        var response = await SignInAsync(host);

        await ShouldBeTheGatesRefusalAsync(response);
        _handled.Should().Be(0, "a refused request never reaches its handler");
        host.Warnings.Where(line => line.StartsWith("Rate limit refused", StringComparison.Ordinal))
            .Should().ContainSingle("one rejection line, as for every refusal of the limiter")
            .Which.Should().Contain("limiter argon2id,").And.Contain("client " + Network);
    }

    [Fact]
    public async Task Login_TwentyFiveRefusalsOfTheGate_GiveTheirPlacesBack_SoTheNetworkKeepsItsWholeAllowance()
    {
        await using var gate = await FullArgon2idGate.CreateAsync();
        await using var host = await StartAsync(gate.Gate);

        for (var attempt = 0; attempt < 25; attempt++)
        {
            await ShouldBeTheGatesRefusalAsync(await SignInAsync(host));
        }

        await gate.OpenAsync();

        for (var attempt = 0; attempt < 20; attempt++)
        {
            (await SignInAsync(host)).StatusCode.Should().Be(Failed, "nothing was guessed while the gate was full");
        }

        _handled.Should().Be(20);
        var refused = await SignInAsync(host);
        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        refused.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(60), "the allowance's own refusal, at its twenty-first failure");
    }

    /// <summary>
    /// F8 (deviation 494 (a)): a sign-in whose caller leaves while it waits for a permit ends as the caller's
    /// cancellation, not as a refusal, and gives its place back uncounted: its handler never ran, so nothing was guessed.
    /// The gate's one permit is held and its queue has room; its clock never moves, so the second never ends.
    /// </summary>
    [Fact]
    public async Task Login_ACallerWhoLeavesWhileWaiting_EndsAsACancellation_AndTheNetworkKeepsItsWholeAllowance()
    {
        using var gate = new Argon2idGate(1, 1, new SteppingTimerClock(new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero)));
        var held = await gate.TryEnterAsync(CancellationToken.None);
        held.Should().NotBeNull("a fresh gate gives its first permit");
        await using var host = await StartAsync(gate);

        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Sender.Setup(s => s.Send(It.IsAny<LoginCommand>(), It.IsAny<CancellationToken>()))
            .Returns(async (IRequest<ErrorOr<LoginResponse>> request, CancellationToken cancellationToken) =>
            {
                waiting.TrySetResult();
                try
                {
                    var result = await Gated<LoginCommand, LoginResponse>(
                        host, (LoginCommand)request, () => UserErrors.InvalidCredentials, cancellationToken);
                    ended.TrySetResult(null);
                    return result;
                }
                catch (Exception exception)
                {
                    ended.TrySetResult(exception);
                    throw;
                }
            });

        using var leaving = new CancellationTokenSource();
        var call = SignInAsync(host, leaving.Token);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(30));
        leaving.Cancel();

        (await ended.Task.WaitAsync(TimeSpan.FromSeconds(30))).Should().BeAssignableTo<OperationCanceledException>(
            "the caller's cancellation is thrown, never answered as a refusal");
        await FluentActions.Awaiting(() => call.WaitAsync(TimeSpan.FromSeconds(30)))
            .Should().ThrowAsync<OperationCanceledException>();
        _handled.Should().Be(0, "the request never reached its handler");

        held!.Dispose();
        for (var attempt = 0; attempt < 20; attempt++)
        {
            (await SignInAsync(host)).StatusCode.Should().Be(Failed, "the caller who left guessed nothing");
        }

        _handled.Should().Be(20);
        var refused = await SignInAsync(host);
        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        refused.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(60), "the allowance's own refusal, at its twenty-first failure");
    }

    [Fact]
    public async Task TwoFactorVerify_TheGateFull_IsTheLimitersRefusal_AndItsPlaceGoesBack()
    {
        await using var gate = await FullArgon2idGate.CreateAsync();
        await using var host = await StartAsync(gate.Gate);
        host.Sender.Setup(s => s.Send(It.IsAny<VerifyTwoFactorLoginCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<LoginResponse>> request, CancellationToken cancellationToken) =>
                Gated<VerifyTwoFactorLoginCommand, LoginResponse>(host, (VerifyTwoFactorLoginCommand)request, () => UserErrors.InvalidTwoFactorCode, cancellationToken));

        var response = await PostAsync(host, TwoFactorVerify,
            """{"challengeToken":"a-challenge","code":"123456","useRecoveryCode":false}""");

        await ShouldBeTheGatesRefusalAsync(response);
        _handled.Should().Be(0);

        await gate.OpenAsync();
        for (var attempt = 0; attempt < 20; attempt++)
        {
            (await SignInAsync(host)).StatusCode.Should().Be(Failed, "the second step's refusal gave its place back too");
        }
    }

    [Fact]
    public async Task ChangePassword_TheGateFull_IsTheLimitersRefusal()
    {
        await using var gate = await FullArgon2idGate.CreateAsync();
        await using var host = await StartAsync(gate.Gate);
        host.Sender.Setup(s => s.Send(It.IsAny<ChangePasswordCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<Success>> request, CancellationToken cancellationToken) =>
                Gated<ChangePasswordCommand, Success>(host, (ChangePasswordCommand)request, () => Result.Success, cancellationToken));

        var response = await PostAsync(host, ChangePassword,
            """{"currentPassword":"the current one","newPassword":"a new long password","confirmNewPassword":"a new long password"}""",
            asUser: Guid.NewGuid());

        await ShouldBeTheGatesRefusalAsync(response);
        _handled.Should().Be(0);
    }

    /// <summary>OI-318: its handler sends the marked request, and passes the refusal on.</summary>
    [Fact]
    public async Task SignInWithNewPassword_TheGateFull_IsTheLimitersRefusal()
    {
        await using var gate = await FullArgon2idGate.CreateAsync();
        await using var host = await StartAsync(gate.Gate);
        host.Sender.Setup(s => s.Send(It.IsAny<SignInWithNewPasswordCommand>(), It.IsAny<CancellationToken>()))
            .Returns(async (IRequest<ErrorOr<LoginResponse>> request, CancellationToken cancellationToken) =>
            {
                var changed = await Gated<ReplaceOwedPasswordCommand, Success>(
                    host, new ReplaceOwedPasswordCommand(TestHelpers.CreateUser(), ((SignInWithNewPasswordCommand)request).NewPassword),
                    () => Result.Success, cancellationToken);
                return (ErrorOr<LoginResponse>)changed.Errors;
            });

        var response = await PostAsync(host, SignInWithNewPassword,
            """{"ticket":"a-ticket","newPassword":"a new long password","confirmNewPassword":"a new long password"}""");

        await ShouldBeTheGatesRefusalAsync(response);
        _handled.Should().Be(0);
    }

    /// <summary>
    /// The request through the behaviors a container builds for it, the gate's as the API registers it, with the host's
    /// gate and the request's own refusal, in front of a stand-in for its handler.
    /// </summary>
    private async Task<ErrorOr<TResponse>> Gated<TRequest, TResponse>(
        FirstPartyHost host, TRequest request, Func<ErrorOr<TResponse>> handler, CancellationToken cancellationToken)
        where TRequest : IRequest<ErrorOr<TResponse>>
    {
        var services = new ServiceCollection();
        services.AddSingleton(host.Services.GetRequiredService<Auth.Application.Interfaces.IArgon2idGate>());
        services.AddSingleton(host.CapacityRefusalOfTheRequest);
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(Argon2idGateBehavior<,>));
        await using var pipeline = services.BuildServiceProvider();

        RequestHandlerDelegate<ErrorOr<TResponse>> next = _ =>
        {
            Interlocked.Increment(ref _handled);
            return Task.FromResult(handler());
        };
        foreach (var behavior in pipeline.GetServices<IPipelineBehavior<TRequest, ErrorOr<TResponse>>>().Reverse())
        {
            var inner = next;
            next = _ => behavior.Handle(request, inner, cancellationToken);
        }

        return await next(cancellationToken);
    }

    private async Task<FirstPartyHost> StartAsync(Argon2idGate gate)
    {
        var host = await FirstPartyHost.StartAsync(
            [FirstPartyHost.ConsoleApp], cookieEnabled: false, configureRateLimiter: Policies, signInAllowance: new BotDefenseSettings(),
            argon2idGate: gate);

        // A wrong password, as the real handler answers one; the allowance counts it.
        host.Sender.Setup(s => s.Send(It.IsAny<LoginCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<LoginResponse>> request, CancellationToken cancellationToken) =>
                Gated<LoginCommand, LoginResponse>(host, (LoginCommand)request, () => UserErrors.InvalidCredentials, cancellationToken));

        return host;
    }

    /// <summary>The login policy as Program.cs builds it: an anonymous attempt goes through its network's allowance.</summary>
    private static void Policies(RateLimiterOptions options)
    {
        var wide = new RateLimitWideLayer();
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy("login", httpContext =>
            SignInAdmission.Of(httpContext) is { } signIn
                ? signIn.Partition(0)
                : RateLimitSubject.Caller(httpContext, RateLimitAddress.Parse(httpContext.ResolveClientAddress().Address))
                    .FixedWindow("v0:", wide, "login", () => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 20,
                        Window = TimeSpan.FromSeconds(60),
                        QueueLimit = 0
                    }));
        options.OnRejected = RateLimitRefusal.OnRejected;
    }

    /// <summary>
    /// The limiter's own refusal: the status, the transport code, a second's wait, and nothing of the placeholder the
    /// gate's behavior returned in the handler's place.
    /// </summary>
    private static async Task ShouldBeTheGatesRefusalAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        (await FirstPartyHost.ProblemCodeAsync(response)).Should().Be(TransportErrorCodes.RateLimited);
        response.Headers.TryGetValues("Retry-After", out var wait).Should().BeTrue();
        wait!.Single().Should().Be("1", "the gate's queue drains in less than a second");
        (await response.Content.ReadAsStringAsync()).Should().NotContain(UserErrors.AccountLockedUntil(null).Code,
            "the placeholder never reaches the client");
        FirstPartyHost.SetCookies(response).Should().BeEmpty("a refused request issues nothing");
    }

    private static Task<HttpResponseMessage> SignInAsync(FirstPartyHost host, CancellationToken cancellationToken = default) =>
        PostAsync(host, Login, """{"email":"person@example.com","password":"a wrong one"}""", cancellationToken: cancellationToken);

    private static Task<HttpResponseMessage> PostAsync(
        FirstPartyHost host, string path, string json, Guid? asUser = null, CancellationToken cancellationToken = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Origin", FirstPartyHost.ConsoleApp);
        request.ForwardedFor(Network);
        if (asUser is { } user)
        {
            request.Headers.TryAddWithoutValidation("X-Test-User", user.ToString());
        }

        return host.Client.SendAsync(request, cancellationToken);
    }
}
