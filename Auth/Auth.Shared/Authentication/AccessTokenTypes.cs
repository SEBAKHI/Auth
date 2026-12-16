namespace Auth.Shared.Authentication;

/// <summary>
/// The <c>typ</c> header values an access token may carry, for the platform and for an application: the
/// API's platform and userinfo schemes accept these and no other, and so do the gateway's platform
/// parameters (OI-326 PR C), which read the same list.
/// </summary>
/// <remarks>
/// Checking the type is what keeps every other token the platform signs off these schemes whatever its
/// audience says: the rate-limit identity (<c>rl+jwt</c>, OI-326 PR D) and the back-channel logout token
/// (<c>logout+jwt</c>). The SDK keeps its own copy (<c>AuthSystemConstants.AccessTokenTypes</c>), held equal
/// to this one by a test.
/// </remarks>
public static class AccessTokenTypes
{
    /// <summary>
    /// Today every access token is minted with <c>JWT</c>; the two RFC 9068 values are accepted ahead of the
    /// change that starts minting them.
    /// </summary>
    public static readonly IReadOnlyList<string> Accepted = ["JWT", "at+jwt", "application/at+jwt"];
}
