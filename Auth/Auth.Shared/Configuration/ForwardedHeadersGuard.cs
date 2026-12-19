using Microsoft.Extensions.Configuration;

namespace Auth.Shared.Configuration;

/// <summary>
/// Refuses to start while the framework's own forwarded-headers switch is on, in either host (OI-332).
/// </summary>
/// <remarks>
/// <para>
/// With <c>ForwardedHeaders_Enabled</c> true (also set by the environment variable
/// <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c>), ASP.NET Core inserts its own forwarded-headers middleware at
/// the start of the pipeline, takes the forwarded-for header and clears the list of known proxies, so the
/// connection's address becomes whatever any caller writes. In the API Gateway that address would be counted,
/// forwarded and proven to the Auth API as the client's; in the Auth API every limit and record would follow
/// it. The value is read as the framework reads it, so the refusal comes exactly when the framework would turn
/// the middleware on. Each host calls this before it builds, inside a startup step, so the refusal is one Fatal
/// line.
/// </para>
/// </remarks>
public static class ForwardedHeadersGuard
{
    /// <summary>The configuration key the framework reads.</summary>
    public const string FrameworkSwitch = "ForwardedHeaders_Enabled";

    /// <exception cref="InvalidOperationException">The switch is on; the message names it, its source and the way out.</exception>
    public static void EnsureFrameworkForwardingIsOff(IConfiguration configuration)
    {
        if (!string.Equals("true", configuration[FrameworkSwitch], StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        throw new InvalidOperationException(
            $"Refusing to start: {FrameworkSwitch} is true, set by {SourceOf(configuration)} (the " +
            "ASPNETCORE_FORWARDEDHEADERS_ENABLED environment variable sets the same key). The framework would then take " +
            "the address any caller writes in its forwarded-for header as the connection's address: every limit counted " +
            "per network, every recorded address, and the API Gateway's proof of the client would follow the caller's " +
            "choice. Remove the setting from every configuration source and from the application pool's environment.");
    }

    /// <summary>
    /// The configuration source the value comes from: the last one that holds the key, as configuration reads it.
    /// It names a file or an environment prefix, never a value.
    /// </summary>
    private static string SourceOf(IConfiguration configuration) =>
        (configuration as IConfigurationRoot)?.Providers.LastOrDefault(provider => provider.TryGet(FrameworkSwitch, out _))
            ?.ToString() ?? "a configuration source";
}
