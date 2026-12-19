using Auth.Application.Configuration;
using Auth.Shared.RateLimiting;
using Auth_API.Common.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Auth_API.Common.Middleware;

/// <summary>
/// Reserves, before the rate limiter, the place a sign-in attempt holds in its network's failure
/// allowance (OI-326 B1, owner decision Q2), and settles it when the response is complete: given
/// back when the handler marked a success that had room in its window, counted as a failure
/// otherwise; above the allowance, counted only when the bot check asked its provider about the
/// attempt's token (<see cref="SignInAttemptContext.KeepsItsPlace"/>). Runs on the anonymous
/// endpoints of the <c>login</c> policy only; the policy then lets the attempt through without its
/// window, or refuses it when the allowance did (<see cref="SignInAdmission.Partition"/>).
/// </summary>
/// <remarks>
/// <para>
/// Keyed on the client's network always, never on a token the request carries (invariant I1):
/// these endpoints require no person, and counted on a token's holder, every account an attacker
/// opened would be a fresh allowance for guessing someone else's secret.
/// </para>
/// <para>
/// The endpoints of the policy that require a person keep counting each attempt on that person's
/// window, as before. Counters are atomic, and nothing is locked across the request.
/// </para>
/// </remarks>
public sealed class SignInAllowanceMiddleware
{
    private readonly RequestDelegate _next;
    private readonly SignInFailureBudget _budget;
    private readonly IOptionsMonitor<BotDefenseSettings> _botDefense;

    public SignInAllowanceMiddleware(
        RequestDelegate next, SignInFailureBudget budget, IOptionsMonitor<BotDefenseSettings> botDefense)
    {
        _next = next;
        _budget = budget;
        _botDefense = botDefense;
    }

    public async Task InvokeAsync(HttpContext context, SignInAttemptContext attempt)
    {
        if (context.GetEndpoint() is not { } endpoint || !IsAnonymousSignIn(endpoint))
        {
            await _next(context);
            return;
        }

        var admission = _budget.TryReserve(
            RateLimitAddress.Parse(context.ResolveCountedClientAddress().Address),
            passedCheckExtends: endpoint.Metadata.GetMetadata<PassedBotCheckExtendsAllowanceAttribute>() is not null
                && BotCheckRuns(_botDefense.CurrentValue));
        admission.MarkOn(context);

        if (admission.Reservation is not { } reservation)
        {
            // Refused by the policy's partition, which answers as the limiter always does.
            await _next(context);
            return;
        }

        attempt.Hold(admission);
        try
        {
            await _next(context);
        }
        finally
        {
            try
            {
                // Only the handler's marker gives the place back; the status says nothing (E4). Above
                // the allowance, an attempt the bot check never put to its provider gets it back too
                // (deviation 471 (b)).
                if (attempt.KeepsItsPlace)
                {
                    reservation.Failed();
                }
            }
            finally
            {
                reservation.Dispose();
            }
        }
    }

    /// <summary>
    /// An endpoint of the <c>login</c> policy that requires no person: it allows anyone, or names
    /// no authorization at all.
    /// </summary>
    public static bool IsAnonymousSignIn(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == SignInAttemptContext.PolicyName
        && (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null
            || endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Count == 0);

    /// <summary>
    /// The bot check runs when its mode is Monitor or Enforce and both its keys are set: only then
    /// can a verdict be Passed.
    /// </summary>
    private static bool BotCheckRuns(BotDefenseSettings settings) =>
        settings.Mode != BotDefenseMode.Off
        && !string.IsNullOrWhiteSpace(settings.SiteKey)
        && !string.IsNullOrWhiteSpace(settings.TurnstileSecret);
}
