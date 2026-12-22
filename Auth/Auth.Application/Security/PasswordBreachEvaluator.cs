using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using ErrorOr;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth.Application.Security;

/// <summary>
/// Applies the configured breached-password policy. Single shared decision point for the five
/// password-setting handlers: CompleteRegistration, RegisterWithInvitation, ChangePassword,
/// ResetPassword and CreateUser.
/// </summary>
/// <remarks>
/// Any failure of the check that the caller did not cause follows <c>FailOpen</c>, a timeout
/// included: the checker's per-call deadline (and <see cref="HttpClient.Timeout"/> behind it)
/// surfaces as an <see cref="OperationCanceledException"/> while the caller's token is still live.
/// Only the caller's own cancellation propagates. The settings are read once per DI scope
/// (<see cref="IOptionsSnapshot{TOptions}"/>), so a value saved in the console, Enabled included,
/// applies from the next request.
/// <para>
/// Scoped to the request, it keeps the range service's answer for the password it was asked about (OI-329, F1):
/// <see cref="PrefetchAsync"/>, called before the request takes an Argon2id permit, makes the one outside call, and
/// <see cref="EvaluateAsync"/>, at the handler's usual place, decides from that answer. So no permit is held while
/// the service answers, the service is asked once, and the decision, its warning and its log lines come where they
/// always came: a request that fails before its evaluation records nothing.
/// </para>
/// </remarks>
public sealed class PasswordBreachEvaluator : IPasswordBreachEvaluator
{
    private readonly IBreachedPasswordChecker _checker;
    private readonly IPasswordWarningContext _warningContext;
    private readonly BreachedPasswordCheckSettings _settings;
    private readonly ILogger<PasswordBreachEvaluator> _logger;

    /// <summary>
    /// The range service's answer for each password of this request: its count, or the failure the caller did not
    /// cause. One for every request but the manual entry, which sets one password per person.
    /// </summary>
    private readonly List<Answer> _answers = [];

    private const string BreachWarningMessage =
        "This password has appeared in a known data breach. For your security, consider choosing a different one.";

    public PasswordBreachEvaluator(
        IBreachedPasswordChecker checker,
        IPasswordWarningContext warningContext,
        IOptionsSnapshot<PasswordSettings> passwordSettings,
        ILogger<PasswordBreachEvaluator> logger)
    {
        _checker = checker;
        _warningContext = warningContext;
        _settings = passwordSettings.Value.BreachedPasswordCheck;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task PrefetchAsync(string password, CancellationToken cancellationToken)
    {
        // Disabled => fully inert (no external call).
        if (!_settings.Enabled || string.IsNullOrEmpty(password) || AnswerFor(password) is not null)
        {
            return;
        }

        var answer = await AskAsync(password, cancellationToken);
        lock (_answers)
        {
            _answers.Add(answer);
        }
    }

    /// <inheritdoc />
    public async Task<ErrorOr<Success>> EvaluateAsync(string password, CancellationToken cancellationToken)
    {
        // Disabled => fully inert (no external call).
        if (!_settings.Enabled || string.IsNullOrEmpty(password))
        {
            return Result.Success;
        }

        // The answer the prefetch kept for this password, or one asked now.
        var answer = AnswerFor(password);
        if (answer is null)
        {
            answer = await AskAsync(password, cancellationToken);
            lock (_answers)
            {
                _answers.Add(answer);
            }
        }

        if (answer.Failure is { } ex)
        {
            // The caller may have gone away while a transport failure was in flight. Its
            // cancellation wins over that failure: no fail-open success for an abandoned request,
            // and no warning about a check nobody is waiting for.
            cancellationToken.ThrowIfCancellationRequested();

            // Availability failure: don't let an external dependency block password changes by default.
            // A cancellation the caller did not request is a deadline (HttpClient.Timeout or any other),
            // judged by the caller's token rather than the inner exception, which a deadline may not carry.
            var failureKind = ex is OperationCanceledException ? "Timeout" : "Error";

            if (_settings.FailOpen)
            {
                _logger.LogWarning(
                    ex, "Breached-password check failed ({FailureKind}); allowing password (fail-open).", failureKind);
                return Result.Success;
            }

            _logger.LogError(
                ex, "Breached-password check failed ({FailureKind}); rejecting password (fail-closed).", failureKind);
            return UserErrors.PasswordBreachCheckUnavailable;
        }

        var breachCount = answer.Count;

        // Clamped like the checker's TimeoutMs: the console bounds the value, but a file or a
        // direct write does not, and a threshold of 0 would refuse every new password.
        var rejectThreshold = Math.Clamp(
            _settings.RejectThreshold,
            BreachedPasswordCheckSettings.MinRejectThreshold,
            BreachedPasswordCheckSettings.MaxRejectThreshold);
        if (breachCount < rejectThreshold)
        {
            return Result.Success;
        }

        // No line carries the breach count: a high count all but names the password in HIBP's
        // public corpus, and these lines are written inside the request's log scope.
        if (_settings.Mode == BreachAction.Warn)
        {
            _warningContext.Add(new PasswordWarning("User.PasswordBreached", BreachWarningMessage));
            _logger.LogInformation("Breached password accepted with warning (Warn mode).");
            return Result.Success;
        }

        _logger.LogInformation("Breached password rejected (Enforce mode).");
        return UserErrors.PasswordBreached;
    }

    private Answer? AnswerFor(string password)
    {
        // Several passwords of one request are asked about at once (the manual entry).
        lock (_answers)
        {
            return _answers.Find(answer => string.Equals(answer.Password, password, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// Asks the range service once. A failure the caller did not cause is kept for the evaluation to judge, a timeout
    /// included; the caller's own cancellation is thrown.
    /// </summary>
    private async Task<Answer> AskAsync(string password, CancellationToken cancellationToken)
    {
        try
        {
            return new Answer(password, await _checker.GetBreachCountAsync(password, cancellationToken), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new Answer(password, 0, ex);
        }
    }

    /// <summary>What the range service answered for one password: its count, or the failure. Not a record, so no
    /// generated text ever prints the password.</summary>
    private sealed class Answer(string password, int count, Exception? failure)
    {
        public string Password { get; } = password;

        public int Count { get; } = count;

        public Exception? Failure { get; } = failure;
    }
}
