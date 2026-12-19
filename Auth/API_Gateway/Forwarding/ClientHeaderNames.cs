namespace API_Gateway.Forwarding;

/// <summary>
/// The headers besides <c>X-Forwarded-For</c> (<c>ForwardedForProof.CoveredHeaderName</c>) that name a client or
/// show a proxy, as this gateway's files write them (OI-332 PR 2, review of #234): one spelling of each, for the
/// transforms that remove them and for the E17 count of the ones a proxy adds.
/// </summary>
public static class ClientHeaderNames
{
    /// <summary>The client address a proxy such as nginx states.</summary>
    public const string RealIp = "X-Real-IP";

    /// <summary>The client address one CDN states in a header of its own.</summary>
    public const string CfConnectingIp = "CF-Connecting-IP";

    /// <summary>The client address some CDNs state.</summary>
    public const string TrueClientIp = "True-Client-IP";

    /// <summary>The standard forwarded header (RFC 7239), which names a client in its <c>for=</c>.</summary>
    public const string Forwarded = "Forwarded";

    /// <summary>The path prefix a proxy strips, which the Auth API never reads.</summary>
    public const string ForwardedPrefix = "X-Forwarded-Prefix";

    /// <summary>The request id the same CDN adds to every request it forwards.</summary>
    public const string CfRay = "CF-Ray";

    /// <summary>The header a proxy adds to name itself (RFC 9110).</summary>
    public const string Via = "Via";
}
