using System.Net;
using System.Net.Http;
using Auth.Infrastructure.Security;

namespace Auth.Infrastructure.Authentication.BackchannelLogout;

/// <summary>
/// The connection layer of back-channel logout (OI-155 PR B2), layered as every outbound client
/// here is: no redirect followed, no cookie kept, no decompression, and, on top, the
/// <see cref="OutboundAddressGuard"/> at connect time.
/// </summary>
public static class BackchannelLogoutHttp
{
    /// <summary>The User-Agent every delivery carries.</summary>
    public const string UserAgent = "AuthSystem-BackchannelLogout/1.0";

    /// <summary>
    /// The primary handler of <see cref="BackchannelLogoutDelivery.HttpClientName"/>. Private
    /// networks are allowed, since an application's backend often lives on one; loopback only in
    /// local development.
    /// </summary>
    public static SocketsHttpHandler CreatePrimaryHandler(bool allowLoopback) =>
        CreatePrimaryHandler(new OutboundAddressGuard(allowPrivateNetworks: true, allowLoopback));

    /// <summary>The same handler over a given guard (a test supplies its own resolver).</summary>
    public static SocketsHttpHandler CreatePrimaryHandler(OutboundAddressGuard guard) => new()
    {
        // A 3xx is a failure, never followed (§2.8): a redirect would carry the token elsewhere.
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        // No proxy: through one, the guard would check the proxy's address, and the proxy would
        // reach the registered host unchecked.
        UseProxy = false,
        // As many per host as are in flight in all (owner decision D-B2-9 (a)): applications
        // behind one host share it, so a limit of two let one hanging receiver hold both and
        // time out its neighbour. The per-application cap of two, in the sender, still bounds
        // what one receiver holds (A-D1).
        MaxConnectionsPerServer = BackchannelLogoutOptions.Default.MaxConcurrentSends,
        // The handler's own default is infinite: a black-holed receiver would hold the connection
        // attempt past the attempt's deadline (review F3).
        ConnectTimeout = BackchannelLogoutOptions.Default.AttemptTimeout,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = guard.ConnectAsync,
    };
}
