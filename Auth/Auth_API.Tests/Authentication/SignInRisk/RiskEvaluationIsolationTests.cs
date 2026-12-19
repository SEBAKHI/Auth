using System.Diagnostics;
using System.Net;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Authentication;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.IpIntelligence;
using Auth_API.Modules.Authentication.EventHandlers;
using Auth_API.Tests.Helpers;
using MediatR;
using Microsoft.Extensions.Logging;
using static Auth_API.Tests.Authentication.SignInRisk.SignInRiskTestData;
using static Auth_API.Tests.Authentication.SignInRisk.SignInRiskBuilder;

namespace Auth_API.Tests.Authentication.SignInRisk;

/// <summary>
/// S25 PR B (AD10, TS6, ARR-0786, ARR-0790, ARR-0799, ARR-0804): the comparison is the
/// isolation boundary of the sign-in. Whatever its reads do (throw, hang, find a flood, find
/// nothing), the sign-in succeeds, waits at most the budget, keeps its new-device notice, and
/// the operator gets exactly one <c>risk.evaluation-failed</c> line with the account id. What
/// it writes otherwise carries signals and ids, never a place.
/// </summary>
/// <remarks>
/// <para>
/// The budget is measured on the handler's own clock, a <see cref="SteppingTimerClock"/> the
/// test moves by hand, never on the runner's: a loaded runner makes a run slower, never red.
/// </para>
/// <para>
/// Deliberate breaks: pass <c>CancellationToken.None</c> to the reads instead of the deadline
/// (the hanging cases are red as the clock reaches the budget); await the read without the
/// deadline (the read that ignores its token never ends, red); cut at a shorter budget (red
/// one tick before the budget); remove the failure line (the one-line cases are red); drop the
/// session exclusion from the read's arguments (red); read <c>BaselineDays</c> without the
/// retention clamp (red); load the IP data on the sign-in path (the loading case waits, red).
/// </para>
/// </remarks>
public class RiskEvaluationIsolationTests
{
    private static readonly TimeSpan Budget = SignInRiskEventHandler.Budget;

    /// <summary>
    /// Only stops a broken run from hanging the suite. Never a bound on how fast the runner is:
    /// the budget itself is measured on <see cref="_clock"/>.
    /// </summary>
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    private readonly SteppingTimerClock _clock = new(new DateTimeOffset(SignInAt));
    private readonly CapturingLogger<SignInRiskEventHandler> _log = new();
    private readonly FakeRiskReads _reads = new();
    private readonly RiskSettings _risk = new();
    private readonly AccountDeletionSettings _retention = new();

    private SignInRiskEventHandler Handler(IIpIntelligence? data = null, IPublisher? publisher = null) => new(
        _reads,
        Evaluator(data),
        TestHelpers.CreateOptions(_risk),
        TestHelpers.CreateOptions(_retention),
        new Mock<INotificationOutboxRepository>().Object,
        data ?? Data(),
        publisher ?? new Mock<IPublisher>().Object,
        _clock,
        _log);

    private IReadOnlyList<CapturedLogEntry> FailureLines() =>
        _log.Entries.Where(e => e.Message.StartsWith(RiskSignalCodes.EvaluationFailed, StringComparison.Ordinal)).ToList();

    /// <summary>
    /// Waits until the attempt read is under way (its deadline already set), then moves the
    /// handler's clock to the budget, one tick short first: the read is cut exactly when the
    /// clock reaches the budget, never before. Both checks are made the moment the clock moves,
    /// on the token the read was given, so they do not depend on the runner's speed.
    /// </summary>
    private async Task ReachTheBudgetAsync()
    {
        Budget.Should().BeLessThanOrEqualTo(TimeSpan.FromMilliseconds(700),
            "a sign-in waits at most about half a second for its comparison");
        await _reads.AttemptStarted.Task.WaitAsync(HangGuard);

        _clock.Advance(Budget - TimeSpan.FromTicks(1));
        _reads.AttemptsToken.IsCancellationRequested.Should().BeFalse("the read gets the whole budget");

        _clock.Advance(TimeSpan.FromTicks(1));
        _reads.AttemptsToken.IsCancellationRequested.Should().BeTrue("the read is cut when the budget is spent");
    }

    [Fact]
    public async Task Handle_AnAttemptReadThatThrows_GivesUnknown_KeepsDormant_AndOneLine()
    {
        _reads.AttemptsThrow = new InvalidOperationException("the database is gone");
        var signIn = SignIn(Paris, prior: SignInAt.AddDays(-120));

        await Handler().Handle(signIn, CancellationToken.None);

        var line = FailureLines().Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Warning);
        line.Values.Should().Contain(signIn.UserId.ToString()).And.Contain("Failed");
        var anomaly = _log.Entries.Should().ContainSingle(e => e.Message.StartsWith(RiskSignalCodes.AnomalyDetected, StringComparison.Ordinal)).Subject;
        anomaly.Message.Should().Contain("Dormant", "the dormancy signal is read apart and stands (ARR-0786)");
    }

    [Fact]
    public async Task Handle_AnAttemptReadThatNeverAnswers_IsCutAtTheBudget_KeepsDormant_AndOneLine()
    {
        _reads.AttemptsHang = true;
        var signIn = SignIn(Paris, prior: SignInAt.AddDays(-120));

        var handle = Handler().Handle(signIn, CancellationToken.None);
        await ReachTheBudgetAsync();

        await handle.WaitAsync(HangGuard); // a read that never answers is cancelled at the deadline, never waited for
        FailureLines().Should().ContainSingle().Which.Values.Should().Contain("TimedOut");
        _log.Entries.Should().Contain(e => e.Message.Contains("Dormant", StringComparison.Ordinal));
        _reads.AttemptsToken.CanBeCanceled.Should().BeTrue("the read is given the deadline, not None");
    }

    [Fact]
    public async Task Handle_AReadThatIgnoresItsToken_IsStillCutAtTheBudget()
    {
        // A running command ends only when the server acknowledges the cancellation, which a
        // broken connection may never do (review F5). Deliberate break: await the read without
        // the deadline; the handler never ends once the clock reaches the budget, red.
        _reads.AttemptsNeverAnswer = true;

        var handle = Handler().Handle(SignIn(Paris, prior: SignInAt.AddDays(-120)), CancellationToken.None);
        await ReachTheBudgetAsync();

        await handle.WaitAsync(HangGuard);
        FailureLines().Should().ContainSingle().Which.Values.Should().Contain("TimedOut");
        _log.Entries.Should().Contain(e => e.Message.Contains("Dormant", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Handle_ASessionReadThatThrows_LeavesDormantUnknown_SkipsTheAttemptRead_AndOneLine()
    {
        _reads.ActivityThrows = new TimeoutException();
        var signIn = SignIn(Paris, prior: SignInAt.AddDays(-120));

        await Handler().Handle(signIn, CancellationToken.None);

        FailureLines().Should().ContainSingle();
        _reads.AttemptQueries.Should().BeEmpty("with the database failing, the second read is not attempted");
        _log.Entries.Should().NotContain(e => e.Message.StartsWith(RiskSignalCodes.AnomalyDetected, StringComparison.Ordinal),
            "nothing is known, so nothing is unusual");
    }

    [Fact]
    public async Task Handle_NoAttemptRowForThisSignIn_ReadsNoHistory_AndWritesOneLine()
    {
        var signIn = SignIn(Paris, noAttemptRow: true, prior: SignInAt.AddDays(-200));

        await Handler().Handle(signIn, CancellationToken.None);

        _reads.AttemptQueries.Should().BeEmpty();
        FailureLines().Should().ContainSingle().Which.Values.Should().Contain("NoAttemptRow").And.Contain(signIn.UserId.ToString());
        _log.Entries.Should().NotContain(e => e.Message.StartsWith(RiskSignalCodes.AnomalyDetected, StringComparison.Ordinal),
            "no false dormancy for want of a reading (ARR-0799)");
    }

    [Fact]
    public async Task Handle_AFlood_WritesTheFailureLineAndTheAnomaly()
    {
        _reads.Attempts = Flood();
        var signIn = SignIn(Berlin);

        await Handler().Handle(signIn, CancellationToken.None);

        FailureLines().Should().ContainSingle().Which.Values.Should().Contain("Flooded");
        _log.Entries.Should().ContainSingle(e => e.Message.StartsWith(RiskSignalCodes.AnomalyDetected, StringComparison.Ordinal))
            .Which.Message.Should().Contain("AfterFailures");
    }

    [Fact]
    public async Task Handle_AnUnusualSignIn_WritesOneAnomalyLine_WithIdsSignalsAndModeOnly()
    {
        _reads.Attempts = History(Berlin, BerlinMobile);
        var signIn = SignIn(Paris);

        await Handler().Handle(signIn, CancellationToken.None);

        var line = _log.Entries.Where(e => e.Level >= LogLevel.Information).Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Warning);
        line.Message.Should().StartWith("risk.anomaly-detected: unusual sign-in for user " + signIn.UserId);
        line.Values.Should().Contain("NewCountry, NewNetwork").And.Contain("Monitor");
        AssertNoPlaceIn(_log.Entries);
    }

    [Fact]
    public async Task Handle_SignalsThatAreNotUnusual_WriteOneInformationLineWithoutAnEventCode()
    {
        _reads.Attempts = History(Berlin);
        var signIn = SignIn(BerlinMobile);

        await Handler().Handle(signIn, CancellationToken.None);

        var line = _log.Entries.Where(e => e.Level >= LogLevel.Information).Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Information);
        line.Message.Should().NotContain("risk.", "LG4 (4-5): no event code at Information on every sign-in");
        line.Values.Should().Contain("NewNetwork");
        AssertNoPlaceIn(_log.Entries);
    }

    [Fact]
    public async Task Handle_NoSignal_WritesNothing()
    {
        _reads.Attempts = History(Berlin);

        await Handler().Handle(SignIn(BerlinOther), CancellationToken.None);

        _log.Entries.Where(e => e.Level >= LogLevel.Information).Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_AsksForTheRightWindow_AndLeavesThisSignInsOwnSessionAndRowOut()
    {
        _risk.BaselineDays = 365;
        _retention.LoginAttemptRetentionDays = 60;
        var signIn = SignIn(Berlin);

        await Handler().Handle(signIn, CancellationToken.None);

        _reads.ExcludedSessions.Should().Equal(signIn.SessionId);
        var query = _reads.AttemptQueries.Should().ContainSingle().Subject;
        query.CurrentAttemptId.Should().Be(signIn.CurrentAttemptId!.Value);
        query.SignInAt.Should().Be(signIn.SignInAt);
        query.BaselineSince.Should().Be(signIn.SignInAt.AddDays(-60), "never a window whose rows the retention already deleted");
        query.FailuresSince.Should().Be(signIn.SignInAt.AddMinutes(-60));
        query.FloodThreshold.Should().Be(SignInRiskEventHandler.FloodRowsPerDay * 60);
    }

    [Fact]
    public async Task Handle_IpDataStillLoading_NeverMakesTheSignInWait()
    {
        // ARR-0804: a refresh is under way, its download hanging; the sign-in reads what is
        // loaded (nothing yet) and goes on.
        using var folder = new IpDataTestFolder();
        var settings = new RiskSettings { DataDirectory = folder.Path };
        var intelligence = new DbIpIntelligence(TestHelpers.CreateOptions(settings), TimeProvider.System);
        var refresher = new IpDataRefresher(
            intelligence,
            new IpDataDownloadClient(new HttpClient(new HangingHandler()), TimeProvider.System),
            TestHelpers.CreateOptions(settings),
            TimeProvider.System,
            new CapturingLogger<IpDataRefresher>());
        using var stop = new CancellationTokenSource();
        var refreshing = refresher.RefreshAsync(stop.Token);
        _reads.Attempts = History(Berlin);
        var clock = Stopwatch.StartNew();

        await Handler(intelligence).Handle(SignIn(Paris), CancellationToken.None);

        // Waiting on the refresh would take its download budget (60 s); a loaded runner gets slack.
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        refreshing.IsCompleted.Should().BeFalse("the refresh is still waiting on its download");
        _log.Entries.Should().NotContain(e => e.Message.StartsWith(RiskSignalCodes.AnomalyDetected, StringComparison.Ordinal),
            "with no data loaded the country is unknown, not new");
        await stop.CancelAsync();
        await FluentActions.Awaiting(() => refreshing).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task BuildAsync_AComparisonThatHangs_StillSignsInWithinTheBudget_AndSendsTheNewDeviceNoticeOnce()
    {
        _reads.AttemptsHang = true;
        var published = new List<INotification>();
        var publisher = new Mock<IPublisher>();
        var handler = Handler(publisher: publisher.Object);
        publisher
            .Setup(p => p.Publish(It.IsAny<INotification>(), It.IsAny<CancellationToken>()))
            .Returns<INotification, CancellationToken>(async (notification, token) =>
            {
                published.Add(notification);
                if (notification is SignInSucceededEvent signIn)
                {
                    await handler.Handle(signIn, token);
                }
            });

        var build = NewDeviceBuilder(publisher.Object).BuildAsync(
            TestHelpers.CreateUser(email: "user@example.com"), Paris,
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/120.0 Safari/537.36", deviceId: "browser-1",
            AuthenticationMethods.Password, passwordProven: true, CancellationToken.None, establishIdpSession: false);
        await ReachTheBudgetAsync();

        // The comparison's clock moved by the budget and no more: the sign-in ends within it.
        var result = await build.WaitAsync(HangGuard);
        result.IsError.Should().BeFalse("the sign-in never fails for its comparison");
        // Since S25 PR C the notice is decided by the comparison's handler, after the reads
        // (AD7): the comparison ran out of time, so the new-device notice goes, once.
        published.OfType<NewDeviceSignInEvent>().Should().ContainSingle("the notice still goes out once");
        published.OfType<SignInSucceededEvent>().Should().ContainSingle();
        published.OfType<UnusualSignInDetectedEvent>().Should().BeEmpty("Monitor raises nothing");
        FailureLines().Should().ContainSingle().Which.Values.Should().Contain("TimedOut",
            "the read was cut at the deadline: the sign-in's own row was handed over (not NoAttemptRow)");
    }

    private static LoginResponseBuilder NewDeviceBuilder(IPublisher publisher) =>
        Builder(publisher, TestHelpers.ClientAddress(Paris, ClientAddressProvenance.Gateway), PriorSignIn.At(SignInAt.AddDays(-120)));

    private static void AssertNoPlaceIn(IEnumerable<CapturedLogEntry> entries)
    {
        // AD11: no country, network or address in a line, its values included.
        foreach (var entry in entries)
        {
            var text = entry.Message + " " + string.Join(" ", entry.Values);
            text.Should().NotContainAny(Berlin, BerlinMobile, Paris, "\"DE\"", " DE ", " FR ", "64500", "64501", "64502",
                "Germany", "France", "Example Net", "Example Mobile", "owner@example.com");
        }
    }

    /// <summary>The two reads, answering what a test sets, recording what they were asked.</summary>
    private sealed class FakeRiskReads : ISignInRiskReadRepository
    {
        public SignInAttemptEvidence Attempts { get; set; } = History(Berlin);
        public DateTime? Activity { get; set; }
        public Exception? AttemptsThrow { get; set; }
        public Exception? ActivityThrows { get; set; }
        public bool AttemptsHang { get; set; }
        public bool AttemptsNeverAnswer { get; set; }
        public CancellationToken AttemptsToken { get; private set; }

        /// <summary>Set once the attempt read is asked, its token (the deadline) in hand.</summary>
        public TaskCompletionSource AttemptStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<Guid> ExcludedSessions { get; } = [];
        public List<SignInAttemptQuery> AttemptQueries { get; } = [];

        public Task<DateTime?> GetLatestOtherSessionActivityAsync(Guid userId, Guid excludedSessionId, CancellationToken cancellationToken)
        {
            ExcludedSessions.Add(excludedSessionId);
            return ActivityThrows is { } fault ? Task.FromException<DateTime?>(fault) : Task.FromResult(Activity);
        }

        public async Task<SignInAttemptEvidence> GetAttemptEvidenceAsync(SignInAttemptQuery query, CancellationToken cancellationToken)
        {
            AttemptQueries.Add(query);
            AttemptsToken = cancellationToken;
            AttemptStarted.TrySetResult();
            if (AttemptsThrow is { } fault)
            {
                throw fault;
            }

            if (AttemptsNeverAnswer)
            {
                // Ignores its token, as a command on a broken connection can.
                return await new TaskCompletionSource<SignInAttemptEvidence>().Task;
            }

            if (AttemptsHang)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return Attempts;
        }
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
