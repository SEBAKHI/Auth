using System.Security.Cryptography;
using System.Text;
using Auth.Application.Configuration;
using Auth.Domain.Errors;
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
    private readonly ILogger<GatewayTokenValidationMiddleware> _logger;

    public GatewayTokenValidationMiddleware(
        RequestDelegate next,
        ILogger<GatewayTokenValidationMiddleware> logger)
    {
        _next = next;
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
        if (IsExemptPath(path, gatewaySettings.ExemptPaths))
        {
            await _next(context);
            return;
        }

        // Validate gateway token
        if (!context.Request.Headers.TryGetValue(gatewaySettings.TokenHeaderName, out var tokenHeader))
        {
            _logger.LogWarning(
                "Request rejected: Missing gateway token header. Path: {Path}, IP: {IP}",
                path,
                context.Connection.RemoteIpAddress);

            ProblemMapping.Reject(context, AuthErrors.InvalidGatewayToken);
            return;
        }

        if (!IsExpectedToken(tokenHeader, gatewaySettings.ExpectedToken))
        {
            _logger.LogWarning(
                "Request rejected: Invalid gateway token. Path: {Path}, IP: {IP}",
                path,
                context.Connection.RemoteIpAddress);

            ProblemMapping.Reject(context, AuthErrors.InvalidGatewayToken);
            return;
        }

        await _next(context);
    }

    /// <summary>
    /// Whether <paramref name="presented"/> is one value equal to <paramref name="expected"/> (OI-332). The
    /// two are compared as SHA-256 digests in constant time, so the comparison takes as long whatever the
    /// lengths, and two empty values never match. The token admits a direct caller; it proves no client
    /// address (see <see cref="ClientAddressResolver"/>). The one comparison of the gateway token: the
    /// gateway's settings pull uses it too.
    /// </summary>
    internal static bool IsExpectedToken(StringValues presented, string? expected)
    {
        if (presented.Count != 1 || string.IsNullOrEmpty(presented[0]) || string.IsNullOrEmpty(expected))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(presented[0]!)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
    }

    private static bool IsExemptPath(string path, string[] exemptPaths)
    {
        foreach (var exempt in exemptPaths)
        {
            // An empty entry would prefix-match every path and exempt the
            // whole API; the database layer also pads shrunk arrays with
            // empty tombstones that must be ignored here.
            if (string.IsNullOrWhiteSpace(exempt))
            {
                continue;
            }

            if (exempt.EndsWith('/'))
            {
                // Prefix match for paths ending with /
                if (path.StartsWith(exempt, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else
            {
                // Exact match or prefix match
                if (path.Equals(exempt, StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(exempt + "/", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }
}
