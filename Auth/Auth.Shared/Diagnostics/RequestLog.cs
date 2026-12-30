using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.AspNetCore;
using Serilog.Events;

namespace Auth.Shared.Diagnostics;

/// <summary>
/// The level of both hosts' request lines, decided in one place: what the rate limiter did not let through is written at
/// Debug, below the level the hosts ship with, so nobody writes more of these lines than their limits admit.
/// </summary>
/// <remarks>
/// That is a refusal, whose own line and count the operator reads instead (<see cref="RefusalTally"/>), and what
/// is answered before the limiter: a preflight, a redirect. An operator who wants these lines sets
/// <c>Serilog:MinimumLevel:Override:Serilog.AspNetCore</c> to <c>Debug</c>.
/// </remarks>
public static class RequestLog
{
    private static readonly object Admitted = new();

    /// <summary>
    /// A fault or a status above 499 at Error, wherever it was answered; what the limiter let through at Information;
    /// the rest at Debug.
    /// </summary>
    public static void Configure(RequestLoggingOptions options) =>
        options.GetLevel = (context, _, exception) =>
            exception is not null || context.Response.StatusCode > 499 ? LogEventLevel.Error
            : context.Items.ContainsKey(Admitted) ? LogEventLevel.Information
            : LogEventLevel.Debug;

    /// <summary>Marks what the rate limiter let through: right after <c>UseRateLimiter</c>.</summary>
    public static IApplicationBuilder UseAdmittedRequests(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            context.Items[Admitted] = Admitted;
            return next(context);
        });
}
