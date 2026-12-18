using Microsoft.Extensions.Configuration;

namespace Auth_API.Common;

/// <summary>
/// Refuses to start while the framework's own forwarded-headers switch is on (OI-332).
/// </summary>
/// <remarks>
/// <para>
/// With <c>ForwardedHeaders_Enabled</c> true (also set by the environment variable
/// <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c>), ASP.NET Core inserts its own forwarded-headers middleware
/// at the start of the pipeline, takes <c>X-Forwarded-For</c> and clears the list of known proxies, so the
/// connection's address becomes whatever any caller writes. This API reads a forwarded address only with
/// the gateway's proof (<see cref="ClientAddressResolver"/>), and its own <c>UseForwardedHeaders</c> takes
/// <c>X-Forwarded-Proto</c> alone: the switch would undo both without a line of code changing.
/// </para>
/// <para>
/// The value is read as the framework reads it, so the refusal comes exactly when the framework would
/// turn the middleware on.
/// </para>
/// </remarks>
public static class ForwardedHeadersGuard
{
    /// <summary>The configuration key the framework reads.</summary>
    public const string FrameworkSwitch = "ForwardedHeaders_Enabled";

    /// <exception cref="InvalidOperationException">The switch is on; the message names it and the way out.</exception>
    public static void EnsureFrameworkForwardingIsOff(IConfiguration configuration)
    {
        if (!string.Equals("true", configuration[FrameworkSwitch], StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        throw new InvalidOperationException(
            $"Refusing to start: {FrameworkSwitch} is true (or the ASPNETCORE_FORWARDEDHEADERS_ENABLED environment " +
            "variable is). The framework would then take the address any caller writes in its forwarded-for header as " +
            "the connection's address, and every limit counted per network and every recorded address would be the " +
            "caller's choice. Remove the " +
            "setting from every configuration source and from the application pool's environment: this API reads a " +
            "forwarded client address only with the API Gateway's proof.");
    }
}
