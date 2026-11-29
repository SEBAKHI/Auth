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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Auth_API.Tests.Authentication.BackchannelLogout;

/// <summary>
/// OI-155 PR B2: the back-channel logout sender, from a queued notice to the receiver's answer.
/// The real queue, resolver, delivery and sender over a recording HTTP handler, with the times
/// shortened to milliseconds (<see cref="BackchannelLogoutOptions"/>): TB2-1 (who is told),
/// TB2-4 (outcomes and retries), TB2-6 (the switch), TB2-12 (fairness), TB2-13 (the 403 retry),
/// and the review fixes F1 (the registration re-read before every attempt), F2 (https at send
/// time), F4 (the registration before the row) and F5 (one line per interval).
/// </summary>
/// <remarks>
/// Deliberate breaks, run on CI (the test assembly cannot load on the authoring machine): the
/// per-application cap removed (TB2-12 red) and the 403 rule dropped (TB2-13 red), in 94548d59;
/// the switch ignored (TB2-6), the inactive filter removed (TB2-1), a 3xx classified as
/// unavailable (TB2-4), the re-check skipped (F1), the scheme check removed (F2), the row read
/// first (F4) and the per-notice lines restored (F5), in the review's break commit.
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
    private readonly Mock<IUserSessionRepository> _sessionRows = new();
    private readonly CapturingLogger<BackchannelLogoutSender> _senderLog = new();
    private readonly CapturingLogger<BackchannelLogoutDelivery> _deliveryLog = new();
    private readonly CapturingLogger<BackchannelLogoutTargetResolver> _resolverLog = new();
    private readonly CapturingLogger<BackchannelLogoutQueue> _queueLog = new();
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
        _sessionRows
            .Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => _sessions.GetValueOrDefault(id));

        var services = new ServiceCollection();
        services.AddScoped(_ => applications.Object);
        services.AddScoped(_ => _sessionRows.Object);
        var provider = services.BuildServiceProvider();

        var counters = _counters = new BackchannelLogoutCounters();
        _queue = new BackchannelLogoutQueue(options, counters, _queueLog);
        var resolver = new BackchannelLogoutTargetResolver(
            provider.GetRequiredService<IServiceScopeFactory>(), options, TimeProvider.System, _resolverLog);
        _delivery = new BackchannelLogoutDelivery(
            new SingleClientFactory(_receiver), _tokens, resolver, TestHelpers.CreateOptions(_idp), options, counters,
            TimeProvider.System, _deliveryLog);
        _sender = new BackchannelLogoutSender(
            _queue, resolver, _delivery, counters, options, TimeProvider.System, _senderLog);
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
        // Waited for, not slept on (review F10): the sender has read the notice and skipped it.
        await Eventually(() => _counters.SkippedSinceStart == 1, "off, the queued notice is read and skipped");
        _receiver.Calls.Should().BeEmpty("off, a queued notice is skipped at send");

        _idp.BackchannelLogoutEnabled = true;
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));
        await Eventually(() => _receiver.Calls.Count >= 1, "on, it is sent");
        await Task.Delay(100);
        _receiver.Calls.Should().HaveCount(1, "on, the new notice is sent once, and the skipped one never");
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

    // --- Review F1: the registration is re-read before every attempt ---

    [Fact]
    public async Task AnAddressClearedBetweenAttempts_StopsTheRetries_WithOneLine_AndNoFailure()
    {
        Register(Crm, "CRM");
        _receiver.Answer = _ =>
        {
            _applications[Crm] = _applications[Crm]! with { BackchannelLogoutUri = null };
            return HttpStatusCode.ServiceUnavailable;
        };
        await StartAsync(Fast with { RegistrationCacheLifetime = TimeSpan.Zero });

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));

        await Eventually(() => _receiver.Calls.Count == 1, "the first attempt");
        await Eventually(() => _counters.SkippedSinceStart == 1, "the retry finds the address cleared");
        _receiver.Calls.Should().HaveCount(1, "no attempt goes to a cleared address");
        _deliveryLog.Entries.Should().ContainSingle(e => e.Message.Contains("cleared its address"))
            .Which.Level.Should().Be(LogLevel.Information);
        var counts = _counters.Drain().Should().ContainSingle(c => c.ApplicationId == Crm).Subject;
        counts.Failed.Should().Be(0, "a stop on purpose is not a failure");
        counts.Skipped.Should().Be(1);
    }

    [Fact]
    public async Task AnApplicationSwitchedOffBetweenAttempts_GetsNoFurtherAttempt()
    {
        Register(Crm, "CRM");
        _receiver.Answer = _ =>
        {
            _applications[Crm] = _applications[Crm]! with { IsActive = false };
            return HttpStatusCode.ServiceUnavailable;
        };
        await StartAsync(Fast with { RegistrationCacheLifetime = TimeSpan.Zero });

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));

        await Eventually(() => _counters.SkippedSinceStart == 1, "the retry finds the application switched off");
        _receiver.Calls.Should().HaveCount(1);
    }

    [Fact]
    public async Task TheNextAttempt_GoesToTheAddressRegisteredNow()
    {
        Register(Crm, "CRM");
        var answers = new ConcurrentQueue<HttpStatusCode>([HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK]);
        _receiver.Answer = _ =>
        {
            _applications[Crm] = _applications[Crm]! with { BackchannelLogoutUri = "https://moved.example.com/backchannel-logout" };
            return answers.TryDequeue(out var next) ? next : HttpStatusCode.OK;
        };
        await StartAsync(Fast with { RegistrationCacheLifetime = TimeSpan.Zero });

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));

        await Eventually(() => _receiver.Calls.Count == 2, "the retry");
        _receiver.Calls.Select(c => c.Uri.Host).Should().Equal("crm.example.com", "moved.example.com");
    }

    // --- Review F2: https at send time, whatever wrote the row ---

    [Fact]
    public async Task AnHttpAddress_IsNotSentTo_AndSaysSoOnce()
    {
        Register(Crm, "CRM", address: "http://receiver.example.com/backchannel-logout");
        Register(Shop, "SHOP");
        await StartAsync();

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));
        // The control, last: once it arrives, the two before it were dealt with.
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Shop));

        await Eventually(() => _receiver.Calls.Count >= 1, "the control is delivered");
        await Task.Delay(100);
        _receiver.Calls.Should().ContainSingle().Which.Uri.Host.Should().Be("shop.example.com", "a token is never posted in clear");
        _resolverLog.Entries.Should().ContainSingle(e => e.Message.Contains("not https"))
            .Which.Level.Should().Be(LogLevel.Warning);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task AnHttpAddressOnLoopback_IsSentTo_OnlyWhereLoopbackIsAllowed(bool allowLoopback, int expected)
    {
        Register(Crm, "CRM", address: "http://localhost:5299/backchannel-logout");
        Register(Shop, "SHOP");
        await StartAsync(Fast with { AllowLoopback = allowLoopback });

        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Shop));

        await Eventually(() => _receiver.Calls.Any(c => c.Uri.Host == "shop.example.com"), "the control is delivered");
        await Task.Delay(100);
        _receiver.Calls.Count(c => c.Uri.IsLoopback).Should().Be(expected);
    }

    // --- Review F4: the registration before the row ---

    [Fact]
    public async Task ANoticeOfAnApplicationWithNoAddress_ReadsNoSessionRow()
    {
        var bare = Guid.NewGuid();
        _applications[bare] = new BackchannelLogoutRegistration(bare, "BARE", true, null);
        Register(Crm, "CRM");
        await StartAsync();

        // An application-wide end names the application, not the person.
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), UserId: null, bare));
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));

        await Eventually(() => _receiver.Calls.Count >= 1, "the control is delivered");
        _sessionRows.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "an application that registered nothing costs no row read");
    }

    [Fact]
    public async Task ANoticeOfAnApplicationThatCanBeTold_StillReadsTheRow_ForAMissingPerson()
    {
        Register(Crm, "CRM");
        var row = TestHelpers.CreateUserSession(userId: Guid.NewGuid(), applicationId: Crm);
        _sessions[row.Id] = row;
        await StartAsync();

        _queue.TryEnqueue(new BackchannelLogoutNotice(row.Id, UserId: null, Crm));

        await Eventually(() => _receiver.Calls.Count == 1, "the row supplies the person");
        new JsonWebToken(_receiver.Calls.Single().Token).Subject.Should().Be(row.UserId.ToString());
    }

    // --- Review F5: a state repeated for every notice writes one line per interval ---

    [Fact]
    public async Task SwitchedOff_AHundredNotices_WriteOneLine_AndAreSkipped_NotDropped()
    {
        Register(Crm, "CRM");
        _idp.BackchannelLogoutEnabled = false;
        await StartAsync();

        for (var i = 0; i < 100; i++)
        {
            _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));
        }

        await Eventually(() => _counters.SkippedSinceStart == 100, "every notice is read and skipped");
        _senderLog.Entries.Where(e => e.Level == LogLevel.Information).Should().ContainSingle()
            .Which.Message.Should().Contain("switched off");
        _deliveryLog.Entries.Should().BeEmpty();
        var counts = _counters.Drain().Should().ContainSingle(c => c.ApplicationId == Crm).Subject;
        counts.Dropped.Should().Be(0, "switching off is the rollback, not a loss");
        counts.Skipped.Should().Be(100);
    }

    [Fact]
    public async Task AFullQueue_FiftyDrops_WriteOneWarning_AndAreAllCounted()
    {
        // The sender is not started: the queue only fills.
        var counters = new BackchannelLogoutCounters();
        var log = new CapturingLogger<BackchannelLogoutQueue>();
        var queue = new BackchannelLogoutQueue(new BackchannelLogoutOptions { QueueCapacity = 2 }, counters, log);

        for (var i = 0; i < 52; i++)
        {
            queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), null, Crm));
        }

        log.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);
        counters.Drain().Should().ContainSingle(c => c.ApplicationId == Crm).Which.Dropped.Should().Be(50);

        // A new interval writes its first drop again.
        queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), null, Crm));
        log.Entries.Should().HaveCount(2);
        await Task.CompletedTask;
    }

    // --- TB2-12: fairness ---

    [Fact]
    public async Task AHangingReceiver_HoldsTwoRequestsAtMost_AndAnotherApplicationIsToldMeanwhile()
    {
        Register(Crm, "CRM");
        Register(Shop, "SHOP");
        _receiver.Hang = request => request.RequestUri!.Host == "crm.example.com";
        // Each hanging attempt lasts 30 s, far past the wait below, so the order is what is proved.
        await StartAsync(Fast with { AttemptTimeout = TimeSpan.FromSeconds(30) });

        for (var i = 0; i < 6; i++)
        {
            _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Crm));
        }

        await Eventually(() => _receiver.InFlight("crm.example.com") == 2, "the hanging application holds its two");
        _queue.TryEnqueue(new BackchannelLogoutNotice(Guid.NewGuid(), Guid.NewGuid(), Shop));

        // The order (review F10), not a wall-clock bound under one second: the other application
        // is told while the hanging one still holds its two requests, and before any of them ends.
        await Eventually(() => _receiver.Calls.Any(c => c.Uri.Host == "shop.example.com"), "the other application", 10_000);
        _receiver.InFlight("crm.example.com").Should().Be(2, "the hanging application's two are still in flight");
        _receiver.Calls.Count(c => c.Uri.Host == "crm.example.com").Should().Be(2, "its four other notices still wait");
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
