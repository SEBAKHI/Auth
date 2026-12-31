using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.AspNetCore;
using Serilog.Events;

namespace Auth.Shared.Diagnostics;

/// <summary>
/// The level of both hosts' request lines, decided in one place: what a limit refused, and what was answered before the
/// rate limiter, is written at Debug, below the level the hosts ship with, so nobody writes more of these lines than
/// their limits admit.
/// </summary>
/// <remarks>
/// A refusal has its own line and count, which the operator reads instead (<see cref="RefusalTally"/>). Before the
/// limiter stand, among others, a preflight and the redirect to HTTPS. An operator who wants these lines sets
/// <c>Serilog:MinimumLevel:Override:Serilog.AspNetCore</c> to <c>Debug</c>.
/// </remarks>
public static class RequestLog
{
    private static readonly object Admitted = new();

    /// <summary>
    /// A fault or a status above 499 at Error, wherever it was answered; what the limits let through at Information;
    /// the rest at Debug. A 429 is a limit's refusal wherever it was decided: also behind the limiter (the Argon2id
    /// gate, a sign-in's allowance) and, at the gateway, in the API.
    /// </summary>
    public static void Configure(RequestLoggingOptions options) =>
        options.GetLevel = (context, _, exception) =>
            exception is not null || context.Response.StatusCode > 499 ? LogEventLevel.Error
            : context.Items.ContainsKey(Admitted) && context.Response.StatusCode != StatusCodes.Status429TooManyRequests
                ? LogEventLevel.Information
            : LogEventLevel.Debug;

    /// <summary>Marks what the rate limiter let through: right after <c>UseRateLimiter</c>.</summary>
    public static IApplicationBuilder UseAdmittedRequests(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            context.Items[Admitted] = Admitted;
            return next(context);
        });
}
