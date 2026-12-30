using System.Globalization;
using Auth.Shared.Diagnostics;
using Auth.Shared.Http.ErrorContract;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Auth.Shared.RateLimiting;

/// <summary>
/// The one refusal of a limit, for both hosts: the line an operator reads, the status and the wait.
/// </summary>
/// <remarks>
/// The allowances differ by an order of magnitude — twenty a minute for the interactive auth surface
/// against two hundred for registration, over a thousand for the edge's global bucket — so "a 429
/// happened" is not enough to tell an attack from a launch, or a limit set too low from one doing
/// exactly its job. The line says which allowance ran out, and whose it was: every limit in this
/// system is a number an operator is invited to change from the console, and that is what tells them
/// what the change did.
/// <para>
/// Shared between the two hosts on purpose. An operator reads these lines interleaved, so a refusal at
/// the edge and a refusal at the API have to be comparable at a glance and searchable by one string.
/// </para>
/// </remarks>
public static class RateLimitRejection
{
    /// <summary>
    /// The limiter policy the endpoint opted into, or <c>null</c> when nothing on
    /// the endpoint named one.
    /// </summary>
    /// <remarks>
    /// A null here means different things in the two hosts, and neither may
    /// assume the other's meaning: the API attaches every limit to an endpoint,
    /// so null is an anomaly worth seeing; the gateway also runs a limiter that
    /// belongs to no endpoint at all, so null there is ordinary and names it.
    /// </remarks>
    public static string? PolicyOf(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;

    /// <summary>
    /// Refuses <paramref name="context"/>: writes its line at warning level when it is the first of its minute
    /// (<see cref="RefusalTally"/>), and sets the status and <c>Retry-After</c>. It writes no body: the status-code
    /// pages write the problem (ADR 0001) with <c>Http.RateLimited</c>, so a code that a handler recorded before the
    /// refusal is taken away.
    /// </summary>
    /// <param name="context">
    /// The refused request; nothing of its response may be written yet. The line names its route as the browser
    /// request barrier does (<see cref="LoggedRequest.Route"/>): the template, never a value it carries, such as an
    /// invitation's token.
    /// </param>
    /// <param name="category">The category of the host's line.</param>
    /// <param name="limiter">
    /// The allowance that ran out. This is the field an operator searches on, so
    /// it carries the policy name rather than a description of it, followed by
    /// <c>/48</c> when the client's IPv6 /48 refused rather than its own network
    /// (OI-326): the /48 is shared, so a neighbour's traffic may have spent it.
    /// </param>
    /// <param name="client">
    /// Where the request came from. The line writes its network
    /// (<see cref="RateLimitAddress.Network"/>): an IPv4 address, an IPv6 /64, or <c>unknown</c>. One
    /// string therefore finds a client in both hosts' lines, also when the request was counted elsewhere: on
    /// <paramref name="person"/>, or on its application's budget when its client assertion verified (OI-178).
    /// </param>
    /// <param name="person">
    /// The account whose own allowance ran out; <c>null</c>, written <c>none</c>, when it was a network's, an
    /// application's, or the process's own ceiling, which is nobody's.
    /// </param>
    /// <param name="retryAfterSeconds">
    /// What the limiter says is left to wait. The line and the header carry it rounded up, and never 0: a client that
    /// waits as told must not come back too early.
    /// </param>
    public static void Refuse(
        HttpContext context, string category, string limiter, RateLimitAddress client, string? person, double retryAfterSeconds)
    {
        var wait = Math.Max(1, (int)Math.Ceiling(retryAfterSeconds));
        var services = context.RequestServices;
        if (services.GetRequiredService<RefusalTally>().IsFirst(
            $"Rate limit refused by limiter {limiter}", person is null ? $"client {client.Network}" : $"person {person}"))
        {
            services.GetRequiredService<ILoggerFactory>().CreateLogger(category).LogWarning(
                "Rate limit refused {Method} {Path}: limiter {Limiter}, client {ClientId}, person {Person}, retry after {RetryAfterSeconds}s",
                context.Request.Method,
                LoggedRequest.Route(context),
                limiter,
                client.Network,
                person ?? "none",
                wait);
        }

        context.Items.Remove(ProblemItems.Code);
        context.Items.Remove(ProblemItems.Args);
        RequestLog.Refused(context);
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = wait.ToString(CultureInfo.InvariantCulture);
    }
}
