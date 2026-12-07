using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.SignInRisk;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Authentication;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth_API.Modules.Authentication.EventHandlers;

/// <summary>
/// Compares each platform sign-in with the account's history and writes what it finds (S25,
/// AD10): the isolation boundary between the comparison and the sign-in. Best-effort: a
/// failure is one Warning line and nothing else, and the sign-in it describes is already
/// complete.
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
/// This release measures only (no mode yet): an unusual sign-in is one
/// <see cref="RiskSignalCodes.AnomalyDetected"/> Warning; signals that do not make a sign-in
/// unusual are one Information line without an event code, so the measurement can count them
/// without an event code per request (LG4 (4-5)); no signal, no line. Nobody is notified,
/// nothing is refused, and no lock is touched. No line carries a country, a network, an
/// address, an email address or a user agent (AD11).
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

    /// <summary>The only behaviour of this release; written on the anomaly line so a later mode can be told apart.</summary>
    public const string Mode = "Monitor";

    private readonly ISignInRiskReadRepository _repository;
    private readonly ISignInRiskEvaluator _evaluator;
    private readonly IOptionsMonitor<RiskSettings> _riskSettings;
    private readonly IOptionsMonitor<AccountDeletionSettings> _retentionSettings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SignInRiskEventHandler> _logger;

    public SignInRiskEventHandler(
        ISignInRiskReadRepository repository,
        ISignInRiskEvaluator evaluator,
        IOptionsMonitor<RiskSettings> riskSettings,
        IOptionsMonitor<AccountDeletionSettings> retentionSettings,
        TimeProvider timeProvider,
        ILogger<SignInRiskEventHandler> logger)
    {
        _repository = repository;
        _evaluator = evaluator;
        _riskSettings = riskSettings;
        _retentionSettings = retentionSettings;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task Handle(SignInSucceededEvent notification, CancellationToken cancellationToken)
    {
        var started = _timeProvider.GetTimestamp();
        var outcome = new ReadOutcome();
        try
        {
            var input = await ReadAsync(notification, outcome, cancellationToken);
            Write(notification, _evaluator.Evaluate(input));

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

    private void Write(SignInSucceededEvent signIn, RiskAssessment assessment)
    {
        if (assessment.IsAnomalous)
        {
            _logger.LogWarning(
                "{EventCode}: unusual sign-in for user {UserId}: {Signals} (unknown: {UnknownSignals}, mode {Mode})",
                RiskSignalCodes.AnomalyDetected, signIn.UserId, assessment.Present, assessment.Unknown, Mode);
        }
        else if (assessment.Present != 0)
        {
            _logger.LogInformation(
                "Sign-in signals for user {UserId}: {Signals} (unknown: {UnknownSignals}), not unusual",
                signIn.UserId, assessment.Present, assessment.Unknown);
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
