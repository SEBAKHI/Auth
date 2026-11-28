namespace Auth.Domain.Constants;

/// <summary>
/// The fixed values of OpenID Connect Back-Channel Logout 1.0 (OI-155 PR B2): what this server
/// sends an application whose session it ended, at the address the application registered.
/// </summary>
public static class BackchannelLogoutTokens
{
    /// <summary>
    /// The <c>typ</c> header of a logout token (specification §2.4). A logout token is never a
    /// credential: every bearer scheme, here and in the SDK, accepts only an access token's type.
    /// </summary>
    public const string TokenType = "logout+jwt";

    /// <summary>The member of the token's <c>events</c> claim that names it a logout token (§2.4).</summary>
    public const string EventType = "http://schemas.openid.net/event/backchannel-logout";

    /// <summary>
    /// How long a logout token is accepted: from <c>iat</c> to <c>exp</c>. Two minutes, as the
    /// specification recommends; each delivery attempt signs a new one.
    /// </summary>
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromSeconds(120);

    /// <summary>The form field the token is posted in (§2.5).</summary>
    public const string FormField = "logout_token";
}
