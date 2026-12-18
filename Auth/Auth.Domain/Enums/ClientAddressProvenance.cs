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

    /// <summary>
    /// The address the gateway stated for the request: the one <c>X-Forwarded-For</c> value its proof,
    /// under the forwarding key, verifies (OI-332).
    /// </summary>
    Gateway = 1,

    /// <summary>
    /// The first <c>X-Forwarded-For</c> entry of a request without a valid gateway proof, believed only
    /// under <c>Gateway:ForwardedForTrust = Legacy</c> (OI-332): any caller can state it, so it is never
    /// compared. Removed with Legacy by SUNSET(S15).
    /// </summary>
    Unverified = 2,
}
