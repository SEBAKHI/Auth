using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.SignInRisk;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Authentication;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth_API.Modules.Authentication.EventHandlers;

/// <summary>
/// Compares each platform sign-in with the account's history, writes what it finds, and
/// decides the sign-in's notice (S25, AD7, AD10): the isolation boundary between the
/// comparison and the sign-in. Best-effort and never throws: the sign-in it describes is
/// already complete.
/// </summary>
/// <remarks>
/// <para>
/// The two reads share one deadline, <see cref="Budget"/>, from the moment the sign-in is
/// handed over; the sign-in never waits longer for its comparison. The account's other
/// sessions are read first and on their own, so a read of the attempt rows that runs out of
/// time leaves the dormancy signal standing (ARR-0786). What could not be read is unknown,
/// never absent, and one <see cref="RiskSignalCodes.EvaluationFailed"/> line says so with
/// the account id and the time spent (ARR-0790).
/// </para>
/// <para>
/// An unusual sign-in is one <see cref="RiskSignalCodes.AnomalyDetected"/> Warning carrying
/// the mode in force; signals that do not make a sign-in unusual are one Information line
/// without an event code, so the measurement can count them without an event code per
/// request (LG4 (4-5)); no signal, no line. No line carries a country, a network, an
/// address, an email address or a user agent (AD11).
/// </para>
/// <para>
/// The notice is decided once, after the comparison and outside its try, from the mode
/// read once at the start (the same reading the anomaly line names). Under
/// <see cref="RiskMode.Notify"/> an unusual sign-in raises <see cref="UnusualSignInDetectedEvent"/>:
/// its email replaces the new-device email, unless the hour floor holds it
/// (<see cref="UnusualEmailFloor"/>, ARR-0801), and its audit row is written either way.
/// Everywhere else (<see cref="RiskMode.Monitor"/>, a usual sign-in, a comparison that
/// failed or ran out of time, a held email, a raising that failed) the new-device email goes
/// out exactly when the device ledger found it due, as before. So <c>Notify</c> never sends
/// less than <c>Monitor</c> for one sign-in. Every follow-on publication gets
/// <see cref="CancellationToken.None"/>, never the comparison's deadline: an email cut at the
/// deadline would be lost. Nothing is ever refused, and no lock is touched.
/// </para>
/// </remarks>
public sealed class SignInRiskEventHandler : INotificationHandler<SignInSucceededEvent>
{
    /// <summary>The whole time a sign-in's comparison may read for.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(500);

    /// <summary>How far back refused passwords count against a sign-in.</summary>
    public static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(60);

    /// <summary>
    /// The rows per day of the baseline window above which the account's rows are not
    /// searched (ARR-0785; ADR 0008). A person's own sign-ins and mistakes stay far below it:
    /// five wrong passwords lock the account for a while, and a hundred in a row lock it
    /// until a reset. Only a flood of refused attempts reaches it.
    /// </summary>
    public const int FloodRowsPerDay = 250;

    /// <summary>
    /// At most one unusual-sign-in email per person in this long (ARR-0801; ADR 0008). Read
    /// from the delivery log, so it holds across restarts and servers; a constant, not a
    /// setting.
    /// </summary>
    public static readonly TimeSpan UnusualEmailFloor = TimeSpan.FromMinutes(60);

    /// <summary>
    /// The floor's read waits no longer than this (ADR 0008); a read that fails or runs out
    /// answers "not held", so the email goes.
    /// </summary>
    public static readonly TimeSpan FloorBudget = TimeSpan.FromMilliseconds(150);

    private readonly ISignInRiskReadRepository _repository;
    private readonly ISignInRiskEvaluator _evaluator;
    private readonly IOptionsMonitor<RiskSettings> _riskSettings;
    private readonly IOptionsMonitor<AccountDeletionSettings> _retentionSettings;
    private readonly INotificationOutboxRepository _outbox;
    private readonly IIpIntelligence _ipIntelligence;
    private readonly IPublisher _publisher;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SignInRiskEventHandler> _logger;

    public SignInRiskEventHandler(
        ISignInRiskReadRepository repository,
        ISignInRiskEvaluator evaluator,
        IOptionsMonitor<RiskSettings> riskSettings,
        IOptionsMonitor<AccountDeletionSettings> retentionSettings,
        INotificationOutboxRepository outbox,
        IIpIntelligence ipIntelligence,
        IPublisher publisher,
        TimeProvider timeProvider,
        ILogger<SignInRiskEventHandler> logger)
    {
        _repository = repository;
        _evaluator = evaluator;
        _riskSettings = riskSettings;
        _retentionSettings = retentionSettings;
        _outbox = outbox;
        _ipIntelligence = ipIntelligence;
        _publisher = publisher;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task Handle(SignInSucceededEvent notification, CancellationToken cancellationToken)
    {
        // Read once: the decision below and the anomaly line name the same mode.
        var mode = ModeInForce();
        var started = _timeProvider.GetTimestamp();
        var outcome = new ReadOutcome();
        RiskAssessment? assessment = null;
        try
        {
            var input = await ReadAsync(notification, outcome, cancellationToken);
            assessment = _evaluator.Evaluate(input);
            Write(notification, assessment, mode);

            _logger.LogDebug(
                "Sign-in comparison for user {UserId} took {ElapsedMs} ms",
                notification.UserId, ElapsedMs(started));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A fault of the comparison itself: nothing more is known, and no line but this.
            outcome.Fail("Faulted", ex);
        }
        finally
        {
            if (outcome.Reason is { } reason)
            {
                _logger.LogWarning(
                    outcome.Fault,
                    "{EventCode}: the history of the sign-in of user {UserId} was not read ({Reason}) after {ElapsedMs} ms; the signals it feeds are unknown",
                    RiskSignalCodes.EvaluationFailed, notification.UserId, reason, ElapsedMs(started));
            }
        }

        await DecideNoticeAsync(notification, assessment, mode);
    }

    /// <summary>The longest part of a mistyped mode the warning repeats.</summary>
    private const int MaxEchoedMode = 40;

    /// <summary>
    /// The mode in force, read once per sign-in. A section the binder cannot read is
    /// <see cref="RiskMode.Monitor"/>: a broken settings file must not start emailing. A mode
    /// that names neither value is <see cref="RiskMode.Monitor"/> too, and one Warning line
    /// (no event code) from the same reading says so, so an operator who mistyped the switch
    /// is not left believing the notice is on.
    /// </summary>
    private RiskMode ModeInForce()
    {
        RiskSettings settings;
        try
        {
            settings = _riskSettings.CurrentValue;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The sign-in comparison's settings were not read; the mode is Monitor");
            return RiskMode.Monitor;
        }

        if (settings.ModeIsUnrecognised)
        {
            var configured = settings.Mode.Trim();
            _logger.LogWarning(
                "Risk:Mode '{Configured}' is not Monitor or Notify; Monitor is in force",
                configured.Length > MaxEchoedMode ? configured[..MaxEchoedMode] : configured);
        }

        return settings.ModeInForce;
    }

    private async Task<SignInRiskInput> ReadAsync(
        SignInSucceededEvent signIn, ReadOutcome outcome, CancellationToken cancellationToken)
    {
        var retention = _retentionSettings.CurrentValue.EffectiveLoginAttemptRetentionDays;
        var risk = _riskSettings.CurrentValue;
        var baselineDays = risk.EffectiveBaselineDays(retention);

        // One deadline for both reads, on the host's clock.
        using var budget = new CancellationTokenSource(Budget, _timeProvider);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);

        var activityKnown = false;
        DateTime? activity = null;
        try
        {
            activity = await WithinDeadlineAsync(
                _repository.GetLatestOtherSessionActivityAsync(signIn.UserId, signIn.SessionId, deadline.Token),
                deadline.Token);
            activityKnown = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            outcome.Fail(budget.IsCancellationRequested ? "TimedOut" : "Failed", ex);
        }

        SignInAttemptEvidence? attempts = null;
        if (signIn.CurrentAttemptId is not { } currentAttemptId)
        {
            // The settlement found no row to return (ARR-0799): without this sign-in's own
            // row the history cannot be read without counting it, so it is not read at all.
            outcome.Fail("NoAttemptRow");
        }
        else if (outcome.Reason is null)
        {
            try
            {
                attempts = await WithinDeadlineAsync(
                    _repository.GetAttemptEvidenceAsync(
                        new SignInAttemptQuery(
                            signIn.UserId,
                            currentAttemptId,
                            signIn.SignInAt,
                            signIn.SignInAt.AddDays(-baselineDays),
                            signIn.SignInAt - FailureWindow,
                            FloodRowsPerDay * baselineDays),
                        deadline.Token),
                    deadline.Token);

                if (attempts.Flooded)
                {
                    outcome.Fail("Flooded");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                outcome.Fail(budget.IsCancellationRequested ? "TimedOut" : "Failed", ex);
            }
        }

        return new SignInRiskInput(
            signIn, activityKnown, activity, attempts, risk.EffectiveDormancyDays(retention));
    }

    private void Write(SignInSucceededEvent signIn, RiskAssessment assessment, RiskMode mode)
    {
        if (assessment.IsAnomalous)
        {
            _logger.LogWarning(
                "{EventCode}: unusual sign-in for user {UserId}: {Signals} (unknown: {UnknownSignals}, mode {Mode})",
                RiskSignalCodes.AnomalyDetected, signIn.UserId, assessment.Present, assessment.Unknown, mode.ToString());
        }
        else if (assessment.Present != 0)
        {
            _logger.LogInformation(
                "Sign-in signals for user {UserId}: {Signals} (unknown: {UnknownSignals}), not unusual",
                signIn.UserId, assessment.Present, assessment.Unknown);
        }
    }

    /// <summary>
    /// The sign-in's notice, decided once (AD7, ARR-0801). Never throws: a fault here is
    /// one Error line, and the sign-in stands.
    /// </summary>
    /// <param name="assessment">The comparison's outcome; null when the comparison itself faulted.</param>
    private async Task DecideNoticeAsync(SignInSucceededEvent signIn, RiskAssessment? assessment, RiskMode mode)
    {
        try
        {
            if (mode == RiskMode.Notify && assessment is { IsAnomalous: true })
            {
                var held = await IsUnusualEmailHeldAsync(signIn);
                if (await RaiseUnusualSignInAsync(signIn, assessment, held) && !held)
                {
                    // The unusual-sign-in email goes in place of the new-device email.
                    return;
                }
            }

            if (signIn.AlertEligible)
            {
                await PublishNewDeviceNoticeAsync(signIn);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to decide the notice of the sign-in of user {UserId}", signIn.UserId);
        }
    }

    /// <summary>
    /// Whether an unusual-sign-in email already went to this person within the floor before
    /// this sign-in, from the delivery log (durable: no state in memory, AD14). Bounded by
    /// <see cref="FloorBudget"/> and fail-open: a read that fails or runs out answers false,
    /// and the email goes. Two sign-ins at the same instant may both read false and both send.
    /// </summary>
    private async Task<bool> IsUnusualEmailHeldAsync(SignInSucceededEvent signIn)
    {
        var started = _timeProvider.GetTimestamp();
        using var budget = new CancellationTokenSource(FloorBudget, _timeProvider);
        try
        {
            return await WithinDeadlineAsync(
                _outbox.HasMessageSinceAsync(
                    NotificationTypeCodes.UnusualSignIn, signIn.UserId, signIn.SignInAt - UnusualEmailFloor, budget.Token),
                budget.Token);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "The last unusual-sign-in email of user {UserId} was not read ({Reason}) after {ElapsedMs} ms; this one is sent",
                signIn.UserId, budget.IsCancellationRequested ? "TimedOut" : "Failed", ElapsedMs(started));
            return false;
        }
    }

    /// <summary>
    /// Raises the unusual sign-in for its email and its audit row, naming the country and
    /// network of the address the comparison judged (the IP data in memory; unknown names
    /// stay null). Returns whether the raising completed; a fault in dispatch is one Warning
    /// line, and the caller then sends the new-device email if it was due.
    /// </summary>
    private async Task<bool> RaiseUnusualSignInAsync(SignInSucceededEvent signIn, RiskAssessment assessment, bool emailHeld)
    {
        try
        {
            var place = ClientNetworkClassifier.ComparableAddress(signIn.IpAddress, signIn.Provenance) is { } address
                ? _ipIntelligence.Lookup(address)
                : IpFacts.Unknown;

            await _publisher.Publish(
                new UnusualSignInDetectedEvent(
                    EventId: Guid.NewGuid(),
                    UserId: signIn.UserId,
                    Signals: assessment.Present,
                    Email: signIn.Email,
                    DisplayName: signIn.DisplayName,
                    DeviceName: signIn.DeviceName,
                    IpAddress: CanonicalAddress(signIn.IpAddress),
                    CountryName: place.CountryName,
                    NetworkName: place.NetworkName,
                    SignedInAt: signIn.SignInAt,
                    EmailHeld: emailHeld,
                    TriggeredBy: signIn.TriggeredBy,
                    OccurredAt: _timeProvider.GetUtcNow()),
                CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to raise the unusual sign-in of user {UserId}", signIn.UserId);
            return false;
        }
    }

    /// <summary>
    /// The address as the unusual-sign-in email may show it: parsed, in its canonical form,
    /// or nothing (the email then shows a dash). Until every hop states the address, the first
    /// forwarded entry is text a caller wrote; only an address, never words or a link, goes
    /// into the owner's security email. The new-device notice keeps the address as it was
    /// recorded, unchanged by this release.
    /// </summary>
    private static string? CanonicalAddress(string? address) =>
        System.Net.IPAddress.TryParse(address?.Trim(), out var parsed) ? parsed.ToString() : null;

    /// <summary>
    /// The new-device notice, exactly as the device ledger decided it: its stamp is already
    /// written, so it is sent once, from here.
    /// </summary>
    private async Task PublishNewDeviceNoticeAsync(SignInSucceededEvent signIn)
    {
        try
        {
            await _publisher.Publish(
                new NewDeviceSignInEvent(
                    signIn.UserId,
                    signIn.Email,
                    signIn.DisplayName,
                    signIn.DeviceName,
                    signIn.IpAddress,
                    signIn.SignInAt),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to publish the new-device notice for user {UserId}", signIn.UserId);
        }
    }

    /// <summary>
    /// The read's answer, or the deadline, whichever comes first. A read is given the deadline
    /// as its token, but a command already running ends only when the server acknowledges the
    /// cancellation, which a broken connection may never do: the sign-in does not wait for
    /// that. The abandoned read finishes on its own and closes its own connection; its fault,
    /// if any, is observed here so it is never an unobserved task exception.
    /// </summary>
    private static async Task<T> WithinDeadlineAsync<T>(Task<T> read, CancellationToken deadline)
    {
        try
        {
            return await read.WaitAsync(deadline);
        }
        catch (OperationCanceledException) when (!read.IsCompleted)
        {
            _ = read.ContinueWith(
                static abandoned => _ = abandoned.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    private long ElapsedMs(long started) => (long)_timeProvider.GetElapsedTime(started).TotalMilliseconds;

    /// <summary>Why the history was not read, the first reason only: one line per sign-in.</summary>
    private sealed class ReadOutcome
    {
        public string? Reason { get; private set; }

        public Exception? Fault { get; private set; }

        public void Fail(string reason, Exception? fault = null)
        {
            if (Reason is null)
            {
                (Reason, Fault) = (reason, fault);
            }
        }
    }
}
