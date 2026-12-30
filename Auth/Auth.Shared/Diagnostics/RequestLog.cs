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
    /// the rest at Debug.
    /// </summary>
    public static void Configure(RequestLoggingOptions options) =>
        options.GetLevel = (context, _, exception) =>
            exception is not null || context.Response.StatusCode > 499 ? LogEventLevel.Error
            : context.Items.ContainsKey(Admitted) ? LogEventLevel.Information
            : LogEventLevel.Debug;

    /// <summary>
    /// Takes the mark away, for <see cref="RateLimiting.RateLimitRejection.Refuse"/>: the limits that stand behind the
    /// limiter (the Argon2id gate, a sign-in's allowance) refuse a request it let through, and that is a refusal too.
    /// </summary>
    internal static void Refused(HttpContext context) => context.Items.Remove(Admitted);

    /// <summary>Marks what the rate limiter let through: right after <c>UseRateLimiter</c>.</summary>
    public static IApplicationBuilder UseAdmittedRequests(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            context.Items[Admitted] = Admitted;
            return next(context);
        });
}
