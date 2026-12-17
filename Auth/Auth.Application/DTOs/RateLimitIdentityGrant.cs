using Auth.Application.Interfaces;
using Microsoft.Extensions.Logging;

namespace Auth.Application.DTOs;

/// <summary>
/// The rate-limit identity a response gives the browser (OI-326 PR D): the signed identity that names a
/// live sign-on session's person, and how long the cookie that carries it lives. The handlers that know
/// the session mint it (a sign-in, a refresh that confirmed its session, the account bar); the HTTP layer
/// only writes it. Never serialized.
/// </summary>
/// <param name="Identity">The signed identity (<see cref="IJwtTokenService.GenerateRateLimitIdentity"/>).</param>
/// <param name="CookieExpiresAt">
/// The session's end when the session outlives the browser ("Stay signed in"), so the cookie lasts what
/// the sign-on cookie lasts; null for a browser-session cookie.
/// </param>
public sealed record RateLimitIdentityGrant(string Identity, DateTime? CookieExpiresAt)
{
    /// <summary>
    /// The identity of <paramref name="person"/>'s live session, which ends at <paramref name="sessionEndsAt"/>;
    /// null when signing it failed, logged as a warning.
    /// </summary>
    /// <remarks>
    /// The identity only decides where requests count. So a failure to sign it never fails the sign-in, the
    /// refresh or the bar read that asked for it: each has already made its changes by then (a refresh has
    /// rotated its token, and a retry would count as reuse). The browser then counts on its network until
    /// its next identity, as one without a cookie does.
    /// </remarks>
    public static RateLimitIdentityGrant? For(
        IJwtTokenService tokens, ILogger logger, Guid person, DateTime sessionEndsAt, bool sessionIsPersistent)
    {
        try
        {
            return new(tokens.GenerateRateLimitIdentity(person, sessionEndsAt), sessionIsPersistent ? sessionEndsAt : null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to sign the rate-limit identity of user {UserId}", person);
            return null;
        }
    }

    /// <summary>
    /// Whether the identity a request presented, already verified, names <paramref name="person"/>. A missing
    /// one, one that did not verify or has expired, names no one.
    /// </summary>
    /// <param name="presented">The verified identity's <c>sub</c>, or null.</param>
    /// <param name="person">The person a live session names.</param>
    public static bool Names(string? presented, Guid person) =>
        Guid.TryParse(presented, out var named) && named == person;
}
