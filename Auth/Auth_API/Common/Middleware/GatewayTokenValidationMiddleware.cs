using Auth.Application.Configuration;
using Auth.Domain.Errors;
using Auth.Shared.Diagnostics;
using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using Auth_API.Common.Errors;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Auth_API.Common.Middleware;

/// <summary>
/// Middleware that validates requests come through the API Gateway.
/// Rejects direct API access when gateway validation is enabled.
/// </summary>
public class GatewayTokenValidationMiddleware
{
    private readonly RequestDelegate _next;
    private readonly RefusalTally _tally;
    private readonly ILogger<GatewayTokenValidationMiddleware> _logger;

    public GatewayTokenValidationMiddleware(
        RequestDelegate next,
        RefusalTally tally,
        ILogger<GatewayTokenValidationMiddleware> logger)
    {
        _next = next;
        _tally = tally;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, IOptionsSnapshot<GatewaySettings> settings)
    {
        var gatewaySettings = settings.Value;

        // Skip validation if disabled
        if (!gatewaySettings.ValidationEnabled)
        {
            await _next(context);
            return;
        }

        // Check if path is exempt
        var path = context.Request.Path.Value ?? string.Empty;
        if (gatewaySettings.ExemptPaths.Any(entry => GatewaySettings.ExemptPathMatches(entry, path)))
        {
            await _next(context);
            return;
        }

        // Validate gateway token
        if (!context.Request.Headers.TryGetValue(gatewaySettings.TokenHeaderName, out var tokenHeader))
        {
            Refuse(context, "Missing gateway token header");
            return;
        }

        if (!IsExpectedToken(tokenHeader, gatewaySettings.ExpectedToken))
        {
            Refuse(context, "Invalid gateway token");
            return;
        }

        // The gateway sent it: its proofs alone count towards their share (R2-24).
        context.Features.Set(GatewayTokenVerified.Instance);
        await _next(context);
    }

    /// <summary>
    /// Refuses the request, and writes its line when it is the first of its minute: counted on the network of the
    /// address that connected, which the line names as it came.
    /// </summary>
    private void Refuse(HttpContext context, string reason)
    {
        var client = context.Connection.RemoteIpAddress;
        if (_tally.IsFirst($"Request rejected: {reason}", $"client {RateLimitAddress.From(client).Network}"))
        {
            _logger.LogWarning("Request rejected: {Reason}. Path: {Path}, IP: {IP}", reason, context.Request.Path, client);
        }

        ProblemMapping.Reject(context, AuthErrors.InvalidGatewayToken);
    }

    /// <summary>
    /// Whether <paramref name="presented"/> is one value equal to <paramref name="expected"/> (OI-332). The
    /// two are compared as SHA-256 digests in constant time, so the comparison takes as long whatever the
    /// lengths, and two empty values never match. The token admits a direct caller; it proves no client
    /// address (see <see cref="ClientAddressResolver"/>). The one comparison of the gateway token: the
    /// gateway's settings pull uses it too.
    /// </summary>
    internal static bool IsExpectedToken(StringValues presented, string? expected) =>
        !string.IsNullOrEmpty(expected) && PresentedSecret.Matches(presented, PresentedSecret.DigestOf(expected));
}
