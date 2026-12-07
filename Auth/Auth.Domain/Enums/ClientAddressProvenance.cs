namespace Auth.Domain.Enums;

/// <summary>
/// Where the client address of a request was learned, and therefore whether it may be
/// compared with the account's history (S25, AD2; IP11).
/// </summary>
/// <remarks>
/// The default is <see cref="Socket"/>: an address whose source nobody stated is never
/// trusted for a comparison.
/// </remarks>
public enum ClientAddressProvenance
{
    /// <summary>
    /// Anything but the gateway's statement: the connection's own peer, an address a caller
    /// passed that differs from the request's, or no request at all. Never compared.
    /// </summary>
    Socket = 0,

    /// <summary>The address the gateway stated for the request (the first <c>X-Forwarded-For</c> entry).</summary>
    Gateway = 1,
}
