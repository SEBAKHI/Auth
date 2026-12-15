using Auth.Application.Common.BotDefense;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth.Application.Behaviors;

/// <summary>
/// MediatR pipeline behavior that runs the bot check (S13, BD3) on every request marked
/// <see cref="IBotProtectedRequest"/>, after validation and before the handler: so before any
/// database read and before the password hash. Every other request passes through untouched.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>Off</c>: nothing is read or called.</item>
/// <item><c>Monitor</c>: the token is verified and the verdict recorded; nothing is refused.</item>
/// <item><c>Enforce</c>: no token is <c>BotDefense.TokenMissing</c>, a refused one
/// <c>BotDefense.TokenRejected</c> (both 400); a check that cannot run follows the fail mode
/// (<see cref="BotDefenseFailurePolicy"/>). With neither key set (Unconfigured) the request goes
/// on: there is no check in place, which the posture reports.</item>
/// </list>
/// Refusals are returned as ErrorOr errors, as <see cref="ValidationBehavior{TRequest,TResponse}"/>
/// returns its own; nothing is thrown. There is no bypass: no header, account or address list
/// skips the check.
/// <para>
/// A sign-in attempt that arrived above its network's failure allowance (OI-326, owner decision
/// Q3 (b)) goes on only when its verdict is <c>Passed</c>, reached here once, as for every request;
/// otherwise it is refused by the allowance, whatever the mode (<see cref="ISignInAllowanceBotCheck"/>).
/// Under Enforce the check's own refusals come first, unchanged.
/// </para>
/// <para>
/// Whether the provider was asked about the token (the verdict made at least one call to it) is
/// told to the allowance (<see cref="ISignInAllowanceBotCheck.ProviderAsked"/>), whatever the
/// verdict, and before anything else reads the verdict: above the allowance, only such an attempt
/// counts when it does not succeed (deviation 471, owner decision (b)). An attempt whose verification
/// throws is told as asked too: the verifier returns every failure as a verdict, so what escapes it
/// is the caller's own cancellation, perhaps while the provider is answering, or a defect. So a
/// request without a token, with a malformed one, or met by an open breaker never spends the second
/// allowance, while every attempt the provider was asked about, or may have been, and that does not
/// succeed still does, its caller gone or not: what one network can make the provider check for
/// nothing stays bounded.
/// </para>
/// </remarks>
public sealed class BotDefenseBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : IErrorOr
{
    private readonly IOptionsMonitor<BotDefenseSettings> _settings;
    private readonly IBotDefenseVerifier _verifier;
    private readonly BotDefenseFailurePolicy _failurePolicy;
    private readonly IBotDefenseVerdictRecorder _recorder;
    private readonly ISignInAllowanceBotCheck _overAllowance;

    public BotDefenseBehavior(
        IOptionsMonitor<BotDefenseSettings> settings,
        IBotDefenseVerifier verifier,
        BotDefenseFailurePolicy failurePolicy,
        IBotDefenseVerdictRecorder recorder,
        ISignInAllowanceBotCheck overAllowance)
    {
        _settings = settings;
        _verifier = verifier;
        _failurePolicy = failurePolicy;
        _recorder = recorder;
        _overAllowance = overAllowance;
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        if (request is not IBotProtectedRequest protectedRequest)
        {
            return await next();
        }

        var settings = _settings.CurrentValue;
        if (settings.Mode == BotDefenseMode.Off)
        {
            // No check runs, so an attempt that needs a passed one has none to show.
            return _overAllowance.RequiresPassedCheck ? RefusedOverAllowance() : await next();
        }

        // Deviation 471 (b): in the second allowance only a request whose token was put to the
        // provider counts when it does not succeed. Whether it was asked never depends on the call
        // returning: the verifier returns every failure as a verdict, so what escapes it is the
        // caller's own cancellation, perhaps while the provider is answering, or a defect, and both
        // count, or leaving mid-call would make the provider work for nothing (round 4, R4-1).
        BotDefenseVerdict verdict;
        try
        {
            verdict = await _verifier.VerifyAsync(protectedRequest.BotToken, protectedRequest.Action, cancellationToken);
        }
        catch (Exception)
        {
            _overAllowance.ProviderAsked();
            throw;
        }

        if (verdict.Attempts > 0)
        {
            _overAllowance.ProviderAsked();
        }

        _recorder.Record(protectedRequest.Action, settings.Mode, verdict);

        if (settings.Mode == BotDefenseMode.Monitor
            || verdict.Kind is BotDefenseVerdictKind.Passed or BotDefenseVerdictKind.Unconfigured)
        {
            return await GoOnAsync(verdict, next);
        }

        Error? refusal = verdict.Kind switch
        {
            BotDefenseVerdictKind.Missing => BotDefenseErrors.TokenMissing,
            BotDefenseVerdictKind.Rejected => BotDefenseErrors.TokenRejected,
            _ => null,
        };

        if (refusal is { } error)
        {
            return (dynamic)new List<Error> { error };
        }

        // Unavailable or Misconfigured: the check could not judge this request. Above the sign-in
        // allowance nothing short of Passed carries it, so it is refused before the fail mode spends
        // a permit of the per-address allowance that sign-ins within their allowance need.
        if (_overAllowance.RequiresPassedCheck)
        {
            return RefusedOverAllowance();
        }

        var decision = _failurePolicy.Decide(settings.FailMode, protectedRequest.Action, protectedRequest.ClientIp);
        if (decision.IsError)
        {
            return (dynamic)decision.Errors;
        }

        return await GoOnAsync(verdict, next);
    }

    /// <summary>
    /// Lets a request the check did not refuse go on, unless it arrived above its network's sign-in
    /// failure allowance (Q3 (b)): then only a <c>Passed</c> verdict carries it.
    /// </summary>
    private async Task<TResponse> GoOnAsync(BotDefenseVerdict verdict, RequestHandlerDelegate<TResponse> next) =>
        _overAllowance.RequiresPassedCheck && verdict.Kind != BotDefenseVerdictKind.Passed
            ? RefusedOverAllowance()
            : await next();

    private TResponse RefusedOverAllowance() => (dynamic)new List<Error> { _overAllowance.Refuse() };
}
