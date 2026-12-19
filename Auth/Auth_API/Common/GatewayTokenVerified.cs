namespace Auth_API.Common;

/// <summary>
/// Set on a request whose gateway token the gateway check verified (OI-332 PR 2, review of #234, R2-24). The
/// client-address resolver counts a gateway proof only on such a request, so a caller that reaches this API
/// directly, on an exempt path or where the check is off, cannot raise the share of proofs that do not verify, nor
/// the Secret keys page's notice to restart the gateway.
/// </summary>
public sealed class GatewayTokenVerified
{
    /// <summary>The one mark: it carries nothing but its presence.</summary>
    public static readonly GatewayTokenVerified Instance = new();

    private GatewayTokenVerified()
    {
    }
}
