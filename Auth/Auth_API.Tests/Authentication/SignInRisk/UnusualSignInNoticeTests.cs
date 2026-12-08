using Auth.Application.Configuration;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Authentication;
using Auth.Domain.ValueObjects;
using Auth_API.Modules.Authentication.EventHandlers;
using Auth_API.Tests.Helpers;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static Auth_API.Tests.Authentication.SignInRisk.SignInRiskTestData;

namespace Auth_API.Tests.Authentication.SignInRisk;

/// <summary>
/// S25 PR C (AD7, TS7, T-C1, T-C2, T-C6): one decision point for a platform sign-in's
/// notice, in the comparison's handler, from the mode read once. <c>Monitor</c> sends exactly
/// the new-device notice it sent before; <c>Notify</c> raises the unusual sign-in in its place
/// when the sign-in is unusual, and never sends less than <c>Monitor</c> for one sign-in. The
/// code exchange keeps its own notice and is never judged.
/// </summary>
/// <remarks>
/// Deliberate breaks, each seen red: raise the unusual sign-in under <c>Monitor</c>; publish
/// the new-device notice beside the unusual one; send nothing when the floor holds the email;
/// publish with the handler's token instead of <c>None</c>; remove the builder's fallback;
/// decide the notice for every caller; read the mode a second time for the decision.
/// </remarks>
public class UnusualSignInNoticeTests
{
    private readonly ScriptedReads _reads = new();
    private readonly RiskSettings _risk = new();
    private readonly CapturingLogger<SignInRiskEventHandler> _log = new();
    private readonly List<(INotification Notification, CancellationToken Token)> _published = [];
    private readonly Mock<IPublisher> _publisher = new();
    private readonly Mock<INotificationOutboxRepository> _outbox = new();

    public UnusualSignInNoticeTests()
    {
        _publisher
            .Setup(p => p.Publish(It.IsAny<INotification>(), It.IsAny<CancellationToken>()))
            .Callback<INotification, CancellationToken>((notification, token) => _published.Add((notification, token)))
            .Returns(Task.CompletedTask);
    }

    private SignInRiskEventHandler Handler(IOptionsMonitor<RiskSettings>? risk = null) => new(
        _reads,
        Evaluator(),
        risk ?? TestHelpers.CreateOptions(_risk),
        TestHelpers.CreateOptions(new AccountDeletionSettings()),
        _outbox.Object,
        Data(),
        _publisher.Object,
        TimeProvider.System,
        _log);

    private IReadOnlyList<T> Published<T>() => _published.Select(p => p.Notification).OfType<T>().ToList();

    /// <summary>An unusual sign-in: from France, where the account signs in from Germany only.</summary>
    private SignInSucceededEvent Unusual(bool alertEligible = true)
    {
        _reads.Attempts = History(Berlin, BerlinMobile);
        return SignIn(Paris, novelty: DeviceNovelty.New, alertEligible: alertEligible);
    }

    // ===== Monitor =====

    [Fact]
    public async Task Monitor_AnUnusualSignIn_SendsTheNewDeviceNoticeAsBefore_AndRaisesNothing()
    {
        var signIn = Unusual();

        await Handler().Handle(signIn, CancellationToken.None);

        Published<NewDeviceSignInEvent>().Should().ContainSingle()
            .Which.Should().Be(new NewDeviceSignInEvent(
                signIn.UserId, signIn.Email, signIn.DisplayName, signIn.DeviceName, signIn.IpAddress, signIn.SignInAt));
        Published<UnusualSignInDetectedEvent>().Should().BeEmpty("Monitor writes the line only");
        _log.Entries.Should().ContainSingle(e => e.Message.StartsWith(RiskSignalCodes.AnomalyDetected, StringComparison.Ordinal))
            .Which.Values.Should().Contain("Monitor");
        _outbox.Verify(o => o.HasMessageSinceAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Never, "the floor is read only for an email that may go");
    }

    [Fact]
    public async Task Monitor_ANoticeThatIsNotDue_IsNotSent()
    {
        await Handler().Handle(Unusual(alertEligible: false), CancellationToken.None);

        _published.Should().BeEmpty();
    }

    // ===== Notify =====

    [Fact]
    public async Task Notify_AnUnusualSignIn_RaisesTheUnusualSignIn_InPlaceOfTheNewDeviceNotice()
    {
        _risk.Mode = "Notify";
        var signIn = Unusual();

        await Handler().Handle(signIn, CancellationToken.None);

        var raised = Published<UnusualSignInDetectedEvent>().Should().ContainSingle().Subject;
        raised.EmailHeld.Should().BeFalse();
        raised.UserId.Should().Be(signIn.UserId);
        raised.TriggeredBy.Should().Be(signIn.UserId, "the account the sign-in proved");
        raised.Signals.Should().Be(RiskSignals.NewDevice | RiskSignals.NewCountry | RiskSignals.NewNetwork);
        raised.Email.Should().Be(signIn.Email);
        raised.DeviceName.Should().Be(signIn.DeviceName);
        raised.IpAddress.Should().Be(Paris);
        raised.CountryName.Should().Be("France", "the name the IP data gives for the address");
        raised.NetworkName.Should().Be("Example Net FR");
        raised.SignedInAt.Should().Be(signIn.SignInAt);
        Published<NewDeviceSignInEvent>().Should().BeEmpty("one email for the sign-in, not two");
        _log.Entries.Should().ContainSingle(e => e.Message.StartsWith(RiskSignalCodes.AnomalyDetected, StringComparison.Ordinal))
            .Which.Values.Should().Contain("Notify", "the line names the mode the decision used");
    }

    [Fact]
    public async Task Notify_AUsualSignIn_SendsTheNewDeviceNoticeAsBefore()
    {
        _risk.Mode = "Notify";
        _reads.Attempts = History(Berlin);

        await Handler().Handle(SignIn(BerlinOther, novelty: DeviceNovelty.New, alertEligible: true), CancellationToken.None);

        Published<NewDeviceSignInEvent>().Should().ContainSingle();
        Published<UnusualSignInDetectedEvent>().Should().BeEmpty();
    }

    [Fact]
    public async Task Notify_AnEmailTheFloorHolds_IsRaisedForTheAuditRow_AndTheNewDeviceNoticeGoes()
    {
        _risk.Mode = "Notify";
        _outbox.Setup(o => o.HasMessageSinceAsync(
                NotificationTypeCodes.UnusualSignIn, It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        await Handler().Handle(Unusual(), CancellationToken.None);

        Published<UnusualSignInDetectedEvent>().Should().ContainSingle().Which.EmailHeld.Should().BeTrue();
        Published<NewDeviceSignInEvent>().Should().ContainSingle("Notify never sends less than Monitor");
    }

    [Fact]
    public async Task Notify_AHeldEmailWithNoNoticeDue_SendsNothing_ButStillRaises()
    {
        _risk.Mode = "Notify";
        _outbox.Setup(o => o.HasMessageSinceAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        await Handler().Handle(Unusual(alertEligible: false), CancellationToken.None);

        Published<UnusualSignInDetectedEvent>().Should().ContainSingle().Which.EmailHeld.Should().BeTrue();
        Published<NewDeviceSignInEvent>().Should().BeEmpty("Monitor would not have sent one either");
    }

    [Fact]
    public async Task Notify_AComparisonOutOfTime_SendsTheNewDeviceNotice()
    {
        _risk.Mode = "Notify";
        _reads.AttemptsHang = true;

        await Handler().Handle(SignIn(Paris, novelty: DeviceNovelty.New, alertEligible: true), CancellationToken.None);

        Published<NewDeviceSignInEvent>().Should().ContainSingle("nothing is known to be unusual");
        Published<UnusualSignInDetectedEvent>().Should().BeEmpty();
    }

    [Fact]
    public async Task Notify_AComparisonOutOfTime_WithDormancyStanding_RaisesTheUnusualSignIn()
    {
        _risk.Mode = "Notify";
        _reads.AttemptsHang = true;

        await Handler().Handle(
            SignIn(Paris, novelty: DeviceNovelty.New, alertEligible: true, prior: SignInAt.AddDays(-120)), CancellationToken.None);

        Published<UnusualSignInDetectedEvent>().Should().ContainSingle()
            .Which.Signals.Should().HaveFlag(RiskSignals.Dormant, "dormancy is read apart and stands (ARR-0786)");
        Published<NewDeviceSignInEvent>().Should().BeEmpty();
    }

    [Fact]
    public async Task Notify_AComparisonThatFaults_SendsTheNewDeviceNotice()
    {
        _risk.Mode = "Notify";
        var faulting = new SignInRiskEventHandler(
            _reads, new ThrowingEvaluator(), TestHelpers.CreateOptions(_risk), TestHelpers.CreateOptions(new AccountDeletionSettings()),
            _outbox.Object, Data(), _publisher.Object, TimeProvider.System, _log);

        await faulting.Handle(Unusual(), CancellationToken.None);

        Published<NewDeviceSignInEvent>().Should().ContainSingle();
        Published<UnusualSignInDetectedEvent>().Should().BeEmpty();
    }

    [Fact]
    public async Task Notify_ARaisingThatFails_FallsBackToTheNewDeviceNotice()
    {
        _risk.Mode = "Notify";
        _publisher
            .Setup(p => p.Publish(It.IsAny<UnusualSignInDetectedEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("dispatch failed"));

        var act = () => Handler().Handle(Unusual(), CancellationToken.None);

        await act.Should().NotThrowAsync();
        Published<NewDeviceSignInEvent>().Should().ContainSingle("Notify never sends less than Monitor");
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("unusual sign-in", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Notify_AnAddressNotStatedByTheGateway_IsNamedNowhere()
    {
        // The place is the one the comparison judged: an address it may not compare has none.
        _risk.Mode = "Notify";
        _reads.Attempts = History(Berlin);

        await Handler().Handle(
            SignIn(Paris, ClientAddressProvenance.Socket, alertEligible: true, prior: SignInAt.AddDays(-120)), CancellationToken.None);

        var raised = Published<UnusualSignInDetectedEvent>().Should().ContainSingle().Subject;
        raised.CountryName.Should().BeNull();
        raised.NetworkName.Should().BeNull();
        raised.IpAddress.Should().Be(Paris, "the address itself is shown, as the new-device notice shows it");
    }

    /// <summary>
    /// REVIEW 211 F3: until every hop states the address, the first forwarded entry is text a
    /// caller wrote. The unusual email shows an address in its canonical form, or a dash;
    /// never words or a link. Deliberate break: pass the recorded text through unchanged.
    /// </summary>
    [Theory]
    [InlineData("203.0.113.9 visit evil.example", null)]
    [InlineData("  2001:0DB8:0:0::1  ", "2001:db8::1")]
    [InlineData("203.0.113.9", "203.0.113.9")]
    public async Task Notify_TheRaisedAddress_IsAnAddressOrNothing(string recorded, string? shown)
    {
        _risk.Mode = "Notify";
        _reads.Attempts = History(Berlin);

        await Handler().Handle(
            SignIn(recorded, ClientAddressProvenance.Socket, alertEligible: true, prior: SignInAt.AddDays(-120)), CancellationToken.None);

        Published<UnusualSignInDetectedEvent>().Should().ContainSingle().Which.IpAddress.Should().Be(shown);
    }

    /// <summary>
    /// REVIEW 211 F4: a mode the settings file mistyped reads Monitor, and says so in one
    /// Warning line without an event code, from the same reading. Deliberate break: drop the
    /// check; the mistyped case goes red.
    /// </summary>
    [Theory]
    [InlineData("Notfiy", 1)]
    [InlineData("Notify,Monitor", 1)]
    [InlineData("Notify", 0)]
    [InlineData(" notify ", 0)]
    [InlineData("", 0)]
    public async Task AMistypedMode_ReadsMonitor_AndSaysSoOnce(string configured, int warnings)
    {
        _risk.Mode = configured;

        await Handler().Handle(Unusual(), CancellationToken.None);

        var lines = _log.Entries.Where(e => e.Message.StartsWith("Risk:Mode", StringComparison.Ordinal)).ToList();
        lines.Should().HaveCount(warnings);
        if (warnings == 1)
        {
            lines[0].Level.Should().Be(LogLevel.Warning);
            lines[0].Message.Should().Contain("Monitor is in force").And.NotContain("risk.", "no new event code (T-C5)");
            Published<UnusualSignInDetectedEvent>().Should().BeEmpty("a mistyped mode is Monitor");
        }
    }

    /// <summary>
    /// REVIEW 211 F8: settings the binder cannot read when the mode is read give Monitor, with
    /// one Warning line: the unusual sign-in sends today's new-device email only. Deliberate
    /// break: answer Notify from that catch; the comparison still runs (the later read
    /// succeeds), so the unusual sign-in would be raised.
    /// </summary>
    [Fact]
    public async Task SettingsThatCannotBeRead_GiveMonitor_AndOneWarning()
    {
        var settings = new ThrowsOnFirstRead(new RiskSettings { Mode = "Notify" });

        await Handler(settings).Handle(Unusual(), CancellationToken.None);

        Published<NewDeviceSignInEvent>().Should().ContainSingle();
        Published<UnusualSignInDetectedEvent>().Should().BeEmpty();
        _log.Entries.Should().ContainSingle(e => e.Message.Contains("settings were not read", StringComparison.Ordinal))
            .Which.Level.Should().Be(LogLevel.Warning);
        _log.Entries.Should().ContainSingle(e => e.Message.StartsWith(RiskSignalCodes.AnomalyDetected, StringComparison.Ordinal))
            .Which.Values.Should().Contain("Monitor");
    }

    [Fact]
    public async Task EveryFollowOnPublication_GetsNone_NeverTheComparisonsDeadlineOrTheCallersToken()
    {
        // An email cut at the deadline would be lost (T-C6).
        _risk.Mode = "Notify";
        _reads.AttemptsHang = true;
        using var caller = new CancellationTokenSource();

        await Handler().Handle(
            SignIn(Paris, novelty: DeviceNovelty.New, alertEligible: true, prior: SignInAt.AddDays(-120)), caller.Token);
        _outbox.Setup(o => o.HasMessageSinceAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        await Handler().Handle(
            SignIn(Paris, novelty: DeviceNovelty.New, alertEligible: true, prior: SignInAt.AddDays(-120)), caller.Token);

        _published.Should().HaveCount(3, "an unusual sign-in, then a held one with its new-device notice");
        _published.Should().OnlyContain(p => p.Token == CancellationToken.None);
    }

    [Fact]
    public async Task TheMode_IsReadOnce_AndTheLineNamesTheModeTheDecisionUsed()
    {
        // A change of the setting between two reads must not split one sign-in's decision
        // from its line (T-C1).
        var risk = new FlippingRiskSettings(first: "Notify", then: "Monitor");

        await Handler(risk).Handle(Unusual(), CancellationToken.None);

        Published<UnusualSignInDetectedEvent>().Should().ContainSingle();
        _log.Entries.Should().ContainSingle(e => e.Message.StartsWith(RiskSignalCodes.AnomalyDetected, StringComparison.Ordinal))
            .Which.Values.Should().Contain("Notify");
    }

    [Theory]
    [InlineData("Monitor", RiskMode.Monitor)]
    [InlineData("Notify", RiskMode.Notify)]
    [InlineData(" notify ", RiskMode.Notify)]
    [InlineData("Notfy", RiskMode.Monitor)]
    [InlineData("1", RiskMode.Monitor)]
    [InlineData("Monitor,Notify", RiskMode.Monitor)]
    [InlineData("1,0", RiskMode.Monitor)]
    [InlineData("", RiskMode.Monitor)]
    [InlineData(null, RiskMode.Monitor)]
    public void ModeInForce_ReadsAnythingButAValidName_AsMonitor(string? mode, RiskMode expected)
    {
        new RiskSettings { Mode = mode! }.ModeInForce.Should().Be(expected, "a typo must not start emailing every account");
    }

    // ===== the builder =====

    [Fact]
    public async Task AHandOverThatThrows_SendsExactlyOneNewDeviceNotice_FromTheBuilder()
    {
        _publisher
            .Setup(p => p.Publish(It.IsAny<SignInSucceededEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("no handler could be built"));

        var result = await NewDeviceSignIn(applicationId: null);

        result.IsError.Should().BeFalse("the sign-in never fails for its notice");
        Published<NewDeviceSignInEvent>().Should().ContainSingle("nothing was decided, so the builder sends it")
            .Which.UserId.Should().Be(_user.Id);
        _published.Where(p => p.Notification is NewDeviceSignInEvent).Should().OnlyContain(p => p.Token == CancellationToken.None);
    }

    [Fact]
    public async Task APlatformSignIn_LeavesItsNoticeToTheHandOver()
    {
        var result = await NewDeviceSignIn(applicationId: null);

        result.IsError.Should().BeFalse();
        Published<NewDeviceSignInEvent>().Should().BeEmpty("the handler decides it, not the builder");
        var signIn = Published<SignInSucceededEvent>().Should().ContainSingle().Subject;
        signIn.AlertEligible.Should().BeTrue("the ledger found the notice due, and the stamp is written");
        signIn.Email.Should().Be(_user.Email);
        signIn.DisplayName.Should().Be(_user.NameToShow);
        signIn.DeviceName.Should().Be("Chrome on Windows");
    }

    [Fact]
    public async Task TheCodeExchange_UnderNotify_KeepsItsNoticeInTheBuilder_AndIsNeverJudged()
    {
        _risk.Mode = "Notify";
        SignInRiskHandOver.Route(_publisher, _risk, observe: (signIn, token) => _published.Add((signIn, token)));

        await NewDeviceSignIn(applicationId: Guid.NewGuid());

        Published<NewDeviceSignInEvent>().Should().ContainSingle("the exchange keeps its notice (D-S25-2 (a))");
        Published<SignInSucceededEvent>().Should().BeEmpty();
        Published<UnusualSignInDetectedEvent>().Should().BeEmpty("an application's sign-in is never judged (AD1)");
    }

    [Fact]
    public async Task APlatformSignIn_UnderMonitor_EndToEnd_SendsOneNewDeviceNotice()
    {
        // The move of the platform notice is invisible under Monitor (stop condition 4).
        SignInRiskHandOver.Route(_publisher, _risk, observe: (signIn, token) => _published.Add((signIn, token)));

        await NewDeviceSignIn(applicationId: null);

        Published<SignInSucceededEvent>().Should().ContainSingle();
        Published<NewDeviceSignInEvent>().Should().ContainSingle();
        Published<UnusualSignInDetectedEvent>().Should().BeEmpty();
    }

    [Fact]
    public void SignInSucceededEvent_HasExactlyOneHandler()
    {
        // The builder's fallback reads a failed hand-over as "nothing was decided". A second
        // handler that ran after the decision and then threw would make it send a second notice.
        // Both assemblies MediatR registers handlers from (Program.cs, AddMediatR) are scanned.
        var handlers = new[]
            {
                typeof(SignInRiskEventHandler).Assembly,
                typeof(Auth.Application.Interfaces.IPasswordHasher).Assembly,
            }
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false }
                && type.GetInterfaces().Contains(typeof(INotificationHandler<SignInSucceededEvent>)))
            .ToList();

        handlers.Should().Equal(typeof(SignInRiskEventHandler));
    }

    private readonly Auth.Domain.Entities.User _user = TestHelpers.CreateUser(email: "user@example.com");

    private Task<ErrorOr.ErrorOr<Auth.Application.DTOs.LoginResponse>> NewDeviceSignIn(Guid? applicationId) =>
        SignInRiskBuilder.Builder(
                _publisher.Object, TestHelpers.ClientAddress(Paris, ClientAddressProvenance.Gateway),
                PriorSignIn.At(SignInAt.AddDays(-3)))
            .BuildAsync(
                _user, Paris, "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/120.0 Safari/537.36", "browser-1",
                AuthenticationMethods.Password, passwordProven: true, CancellationToken.None,
                establishIdpSession: false, applicationId: applicationId);

    /// <summary>The two reads, answering what a test sets.</summary>
    private sealed class ScriptedReads : ISignInRiskReadRepository
    {
        public SignInAttemptEvidence Attempts { get; set; } = History(Berlin);
        public bool AttemptsHang { get; set; }

        public Task<DateTime?> GetLatestOtherSessionActivityAsync(Guid userId, Guid excludedSessionId, CancellationToken cancellationToken) =>
            Task.FromResult<DateTime?>(null);

        public async Task<SignInAttemptEvidence> GetAttemptEvidenceAsync(SignInAttemptQuery query, CancellationToken cancellationToken)
        {
            if (AttemptsHang)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return Attempts;
        }
    }

    private sealed class ThrowingEvaluator : Auth.Application.Features.Authentication.SignInRisk.ISignInRiskEvaluator
    {
        public Auth.Application.Features.Authentication.SignInRisk.RiskAssessment Evaluate(
            Auth.Application.Features.Authentication.SignInRisk.SignInRiskInput input) =>
            throw new InvalidOperationException("a rule faulted");
    }

    /// <summary>A settings monitor whose first read fails (the mode's), and whose later reads answer.</summary>
    private sealed class ThrowsOnFirstRead(RiskSettings value) : IOptionsMonitor<RiskSettings>
    {
        private int _reads;

        public RiskSettings CurrentValue => Interlocked.Increment(ref _reads) == 1
            ? throw new InvalidOperationException("Failed to convert configuration value at 'Risk:BaselineDays'")
            : value;

        public RiskSettings Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<RiskSettings, string?> listener) => null;
    }

    /// <summary>Answers one mode at its first read and another at every later one.</summary>
    private sealed class FlippingRiskSettings(string first, string then) : IOptionsMonitor<RiskSettings>
    {
        private int _reads;

        public RiskSettings CurrentValue => new() { Mode = Interlocked.Increment(ref _reads) == 1 ? first : then };

        public RiskSettings Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<RiskSettings, string?> listener) => null;
    }
}
