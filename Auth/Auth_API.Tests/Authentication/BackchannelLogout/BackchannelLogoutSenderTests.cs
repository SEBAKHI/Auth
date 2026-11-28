using System.Collections.Concurrent;
using System.Net;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Authentication;
using Auth.Infrastructure.Authentication;
using Auth.Infrastructure.Authentication.BackchannelLogout;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Auth_API.Tests.Authentication.BackchannelLogout;

/// <summary>
/// OI-155 PR B2: the back-channel logout sender, from a queued notice to the receiver's answer.
/// The real queue, resolver, delivery and sender over a recording HTTP handler, with the times
/// shortened to milliseconds (<see cref="BackchannelLogoutOptions"/>): TB2-1 (who is told),
/// TB2-4 (outcomes and retries), TB2-6 (the switch), TB2-12 (fairness), TB2-13 (the 403 retry).
/// </summary>
/// <remarks>
/// Deliberate breaks: the per-application cap set to the global one (TB2-12 red); the 403 rule
/// removed from <c>DeliverAsync</c> (TB2-13 red); the switch ignored (TB2-6 red).
/// </remarks>
public sealed class BackchannelLogoutSenderTests : IAsyncDisposable
{
    private static readonly BackchannelLogoutOptions Fast = new()
    {
        AttemptTimeout = TimeSpan.FromMilliseconds(300),
        RetryDelays = [TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(40)],
        ForbiddenRetryDelay = TimeSpan.FromMilliseconds(20),
        SummaryInterval = TimeSpan.FromMinutes(10),
    };

    private readonly JwtSettings _jwt = new()
    {
        Issuer = "https://auth.example.com",
        Audience = "auth-platform",
        KeyId = "test-key",
        PrivateKeyPem = TestSigningKeys.NewPrivateKeyPem()
    };

    private readonly Dictionary<Guid, BackchannelLogoutRegistration?> _applications = [];
    private readonly Dictionary<Guid, Auth.Domain.Entities.UserSession> _sessions = [];
    private readonly Recorder _receiver = new();
    private readonly IdentityProviderSettings _idp = new();
    private readonly JwtTokenService _tokens;
    private BackchannelLogoutQueue _queue = null!;
    private BackchannelLogoutSender _sender = null!;
    private BackchannelLogoutDelivery _delivery = null!;
    private BackchannelLogoutCounters _counters = null!;
    private readonly CancellationTokenSource _stop = new();

    public BackchannelLogoutSenderTests()
    {
        _tokens = TestSigningKeys.Service(_jwt);
    }

    private static readonly Guid Crm = Guid.NewGuid();
    private static readonly Guid Shop = Guid.NewGuid();

    private void Register(Guid applicationId, string code, string? address = null, bool active = true) =>
        _applications[applicationId] = new BackchannelLogoutRegistration(
            applicationId, code, active, address ?? $"https://{code.ToLowerInvariant()}.example.com/backchannel-logout");

    private async Task StartAsync(BackchannelLogoutOptions? options = null)
    {
        options ??= Fast;
        var applications = new Mock<IApplicationRepository>();
        applications
            .Setup(r => r.GetBackchannelLogoutRegistrationAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => _applications.GetValueOrDefault(id));
        var sessions = new Mock<IUserSessionRepository>();
        sessions
            .Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => _sessions.GetValueOrDefault(id));

        var services = new ServiceCollection();
        services.AddScoped(_ => applications.Object);
        services.AddScoped(_ => sessions.Object);
        var provider = services.BuildServiceProvider();

        var counters = _counters = new BackchannelLogoutCounters();
        _queue = new BackchannelLogoutQueue(options, counters, NullLogger<BackchannelLogoutQueue>.Instance);
        var resolver = new BackchannelLogoutTargetResolver(
            provider.GetRequiredService<IServiceScopeFactory>(), options, TimeProvider.System,
            NullLogger<BackchannelLogoutTargetResolver>.Instance);
        _delivery = new BackchannelLogoutDelivery(
            new SingleClientFactory(_receiver), _tokens, TestHelpers.CreateOptions(_idp), options, counters,
            TimeProvider.System, NullLogger<BackchannelLogoutDelivery>.Instance);
        _sender = new BackchannelLogoutSender(
            _queue, resolver, _delivery, counters, options, TimeProvider.System, NullLogger<BackchannelLogoutSender>.Instance);
        await _sender.StartAsync(_stop.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        if (_sender is not null)
        {
            await _sender.StopAsync(CancellationToken.None);
            _sender.Dispose();
        }

        _delivery?.Dispose();
        _tokens.Dispose();
        _stop.Dispose();
    }

    private static async Task Eventually(Func<bool> condition, string because, int milliseconds = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (!condition())
        {
            if (DateTime.UtcNow > until)
            {
                throw new Xunit.Sdk.XunitException("Timed out waiting: " + because);
            }

            await Task.Delay(10);
        }
    }

    // --- TB2-1: who is told ---

    [Fact]
    public async Task ANotice_PostsOneLogoutToken_ToTheApplicationsAddress_ForThatSession()
    {
        Register(Crm, "CRM");
        await StartAsync();
        var user = Guid.NewGuid();
        var session = Guid.NewGuid();

        _queue.TryEnqueue(new BackchannelLogoutNotice(session, user, Crm)).Should().BeTrue();

        await Eventually(() => _receiver.Calls.Count == 1, "one delivery");
        var call = _receiver.Calls.Single();
        call.Uri.Should().Be(new Uri("https://crm.example.com/backchannel-logout"));
        call.Method.Should().Be(HttpMethod.Post);
        call.ContentType.Should().Be("application/x-www-form-urlencoded");
        var token = new JsonWebToken(call.Token);
        token.Typ.Should().Be("logout+jwt");
        token.Audiences.Should().Equal("CRM");
        token.Subject.Should().Be(user.ToString());
        token.GetClaim("sid").Value.Should().Be(session.ToString());
        await Task.Delay(100);
        _receiver.Calls.Should().HaveCount(1, "a 200 is delivered once");
    }

    [Fact]
    public async Task ASessionWhoseRowIsMissing_IsStillTold_WhenItsPathKnewThePersonAndTheApplication()
    {
        // A-D3: the row is written on a path allowed to fail; the cascade knows both ids.
        Register(Crm, "CRM");
        await StartAsync();

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));

        await Eventually(() => _receiver.Calls.Count == 1, "the notice is delivered without a row");
    }

    [Fact]
    public async Task ANoticeOfIdsOnly_ReadsTheSessionRow_ForThePersonAndTheApplication()
    {
        Register(Crm, "CRM");
        var row = TestHelpers.CreateUserSession(userId: Guid.NewGuid(), applicationId: Crm);
        _sessions[row.Id] = row;
        await StartAsync();

        _queue.TryEnqueue(new BackchannelLogoutNotice(row.Id, UserId: null, ApplicationId: null));

        await Eventually(() => _receiver.Calls.Count == 1, "the row supplies both");
        new JsonWebToken(_receiver.Calls.Single().Token).Subject.Should().Be(row.UserId.ToString());
    }

    [Fact]
    public async Task NothingIsSent_ForAPlatformSession_AnUnknownApplication_OneWithoutAnAddress_OrASwitchedOffOne()
    {
        Register(Shop, "SHOP", active: false);
        var noAddress = Guid.NewGuid();
        _applications[noAddress] = new BackchannelLogoutRegistration(noAddress, "BARE", true, null);
        var platform = PlatformSession(Guid.NewGuid());
        _sessions[platform.Id] = platform;
        Register(Crm, "CRM");
        await StartAsync();

        _queue.TryEnqueue(new BackchannelLogoutNotice(platform.Id, null, null));          // platform app's own
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), null, null));        // no row, nothing known
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Shop));     // switched off
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), noAddress)); // no address
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())); // deleted
        // The control, last: once it arrives, the five before it were dealt with.
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));

        await Eventually(() => _receiver.Calls.Count >= 1, "the control is delivered");
        await Task.Delay(100);
        _receiver.Calls.Should().ContainSingle().Which.Uri.Host.Should().Be("crm.example.com");
    }

    // --- TB2-4: outcomes ---

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.Accepted)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    public async Task AnAnswerThatIsNotRetried_IsOneAttempt(HttpStatusCode status)
    {
        Register(Crm, "CRM");
        _receiver.Answer = _ => status;
        await StartAsync();

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));

        await Eventually(() => _receiver.Calls.Count == 1, "one attempt");
        await Task.Delay(200);
        _receiver.Calls.Should().HaveCount(1, $"{(int)status} is not retried");
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task AnUnavailableReceiver_IsTriedThreeTimes_EachWithAFreshToken(HttpStatusCode status)
    {
        Register(Crm, "CRM");
        _receiver.Answer = _ => status;
        await StartAsync();

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));

        await Eventually(() => _receiver.Calls.Count == 3, "two retries");
        await Task.Delay(200);
        _receiver.Calls.Should().HaveCount(3, "two retries, then it is given up");
        _receiver.Calls.Select(c => new JsonWebToken(c.Token).Id).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task AReceiverThatHangs_IsTimedOut_AndTriedThreeTimes()
    {
        Register(Crm, "CRM");
        _receiver.Hang = _ => true;
        await StartAsync();

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));

        await Eventually(() => _receiver.Calls.Count == 3, "each attempt times out, then is retried");
        await Task.Delay(500);
        _receiver.Calls.Should().HaveCount(3);
    }

    [Fact]
    public async Task AFullQueue_DropsTheNotice_AndSaysSo()
    {
        // The sender is not started: the queue only fills.
        var counters = new BackchannelLogoutCounters();
        var queue = new BackchannelLogoutQueue(
            new BackchannelLogoutOptions { QueueCapacity = 2 }, counters, NullLogger<BackchannelLogoutQueue>.Instance);

        queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), null, Crm)).Should().BeTrue();
        queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), null, Crm)).Should().BeTrue();
        queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), null, Crm)).Should().BeFalse();

        counters.Drain().Should().ContainSingle(c => c.ApplicationId == Crm && c.Dropped == 1);
        await Task.CompletedTask;
    }

    // --- TB2-13: a 403 gets one retry ---

    [Fact]
    public async Task AForbiddenThenOk_IsDeliveredOnTheSecondAttempt_WithADifferentJti()
    {
        Register(Crm, "CRM");
        var answers = new ConcurrentQueue<HttpStatusCode>([HttpStatusCode.Forbidden, HttpStatusCode.OK]);
        _receiver.Answer = _ => answers.TryDequeue(out var next) ? next : HttpStatusCode.OK;
        await StartAsync();

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));

        await Eventually(() => _receiver.Calls.Count == 2, "the 403 is retried once");
        await Task.Delay(200);
        _receiver.Calls.Should().HaveCount(2);
        new JsonWebToken(_receiver.Calls[0].Token).Id.Should().NotBe(new JsonWebToken(_receiver.Calls[1].Token).Id);
    }

    [Fact]
    public async Task AForbiddenThenUnavailable_KeepsItsOneRetry_AndTheTwoNetworkRetries()
    {
        // Two budgets: the 403 retry spends none of the retries an unavailable receiver gets.
        Register(Crm, "CRM");
        var answers = new ConcurrentQueue<HttpStatusCode>(
            [HttpStatusCode.Forbidden, HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable]);
        _receiver.Answer = _ => answers.TryDequeue(out var next) ? next : HttpStatusCode.OK;
        await StartAsync();

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));

        await Eventually(() => _receiver.Calls.Count == 4, "one 403 retry, then two network retries");
        await Task.Delay(200);
        _receiver.Calls.Should().HaveCount(4);
    }

    [Fact]
    public async Task AForbiddenTwice_IsRefused_AfterOneRetry()
    {
        Register(Crm, "CRM");
        _receiver.Answer = _ => HttpStatusCode.Forbidden;
        await StartAsync();

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));

        await Eventually(() => _receiver.Calls.Count == 2, "one retry");
        await Task.Delay(200);
        _receiver.Calls.Should().HaveCount(2, "a 403 is retried once only");
    }

    // --- TB2-6: the switch ---

    [Fact]
    public async Task SwitchedOff_NothingIsSent_SwitchedOn_ItIs()
    {
        Register(Crm, "CRM");
        _idp.BackchannelLogoutEnabled = false;
        await StartAsync();

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));
        await Task.Delay(200);
        _receiver.Calls.Should().BeEmpty("off, a queued notice is dropped at send");

        _idp.BackchannelLogoutEnabled = true;
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));
        await Eventually(() => _receiver.Calls.Count == 1, "on, it is sent");
    }

    [Fact]
    public async Task SwitchedOffBetweenAttempts_StopsTheRetries()
    {
        Register(Crm, "CRM");
        _receiver.Answer = _ =>
        {
            _idp.BackchannelLogoutEnabled = false;
            return HttpStatusCode.ServiceUnavailable;
        };
        await StartAsync();

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));

        await Eventually(() => _receiver.Calls.Count == 1, "the first attempt");
        await Task.Delay(300);
        _receiver.Calls.Should().HaveCount(1, "the switch is read before every attempt");
    }

    // --- TB2-12: fairness ---

    [Fact]
    public async Task AHangingReceiver_HoldsTwoRequestsAtMost_AndAnotherApplicationIsToldWithinASecond()
    {
        Register(Crm, "CRM");
        Register(Shop, "SHOP");
        _receiver.Hang = request => request.RequestUri!.Host == "crm.example.com";
        await StartAsync(Fast with { AttemptTimeout = TimeSpan.FromSeconds(10) });

        for (var i = 0; i < 6; i++)
        {
            _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));
        }

        await Eventually(() => _receiver.InFlight("crm.example.com") == 2, "the hanging application holds its two");
        var started = DateTime.UtcNow;
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Shop));

        await Eventually(() => _receiver.Calls.Any(c => c.Uri.Host == "shop.example.com"), "the other application", 1000);
        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(1));
        _receiver.MaxInFlight("crm.example.com").Should().Be(2, "at most two requests to one application at once");
    }

    [Fact]
    public async Task OneApplicationsWaitingNotices_CannotUseUpTheRoomOfTheOthers()
    {
        Register(Crm, "CRM");
        Register(Shop, "SHOP");
        _receiver.Hang = request => request.RequestUri!.Host == "crm.example.com";
        await StartAsync(Fast with { AttemptTimeout = TimeSpan.FromSeconds(10), MaxWaitingPerApplication = 2 });

        // Two in progress, two waiting, two over the application's waiting cap.
        for (var i = 0; i < 6; i++)
        {
            _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));
        }

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Shop));

        await Eventually(() => _receiver.Calls.Any(c => c.Uri.Host == "shop.example.com"), "the other application is still told");
        _counters.Drain().Should().ContainSingle(c => c.ApplicationId == Crm).Which.Dropped.Should().Be(2);
    }

    /// <summary>A platform app's own session: no application (the test helper always names one).</summary>
    private static Auth.Domain.Entities.UserSession PlatformSession(Guid userId)
    {
        var now = DateTime.UtcNow;
        return new Auth.Domain.Entities.UserSession(
            id: Guid.NewGuid(), userId: userId, applicationId: null, refreshTokenId: null,
            sessionTokenHash: "hash", ipAddress: "127.0.0.1", userAgent: "TestAgent/1.0",
            deviceType: Auth.Domain.Enums.DeviceType.Desktop, deviceId: null, deviceName: null, deviceHash: null,
            location: null, createdAt: now, expiresAt: now.AddHours(1), lastActivityAt: now, isActive: true,
            terminatedAt: null, terminationReason: null, methods: default);
    }

    /// <summary>Answers by the rules a test sets, and records every request with its token.</summary>
    private sealed class Recorder : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string, int> _inFlight = new();
        private readonly ConcurrentDictionary<string, int> _maxInFlight = new();
        private readonly object _gate = new();
        private readonly List<Call> _calls = [];

        public Func<HttpRequestMessage, HttpStatusCode> Answer { get; set; } = _ => HttpStatusCode.OK;

        public Func<HttpRequestMessage, bool> Hang { get; set; } = _ => false;

        public IReadOnlyList<Call> Calls
        {
            get
            {
                lock (_gate)
                {
                    return [.. _calls];
                }
            }
        }

        public int InFlight(string host) => _inFlight.GetValueOrDefault(host);

        public int MaxInFlight(string host) => _maxInFlight.GetValueOrDefault(host);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var host = request.RequestUri!.Host;
            var form = await request.Content!.ReadAsStringAsync(cancellationToken);
            var token = Uri.UnescapeDataString(form.Split('=', 2)[1]);
            lock (_gate)
            {
                _calls.Add(new Call(request.RequestUri, request.Method, request.Content.Headers.ContentType?.MediaType, token));
            }

            var now = _inFlight.AddOrUpdate(host, 1, (_, n) => n + 1);
            _maxInFlight.AddOrUpdate(host, now, (_, max) => Math.Max(max, now));
            try
            {
                if (Hang(request))
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }

                return new HttpResponseMessage(Answer(request));
            }
            finally
            {
                _inFlight.AddOrUpdate(host, 0, (_, n) => n - 1);
            }
        }
    }

    private sealed record Call(Uri Uri, HttpMethod Method, string? ContentType, string Token);

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            name.Should().Be(BackchannelLogoutDelivery.HttpClientName);
            return new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        }
    }
}
