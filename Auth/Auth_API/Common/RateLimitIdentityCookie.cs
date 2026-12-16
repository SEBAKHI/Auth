using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Shared.RateLimiting;

namespace Auth_API.Common;

/// <summary>
/// Writes and clears the rate-limit identity cookie (OI-326 PR D, <see cref="RateLimitIdentity"/>), with the
/// IdP session cookie's attributes: host-only, HttpOnly, Secure, SameSite=Lax, Path=/. It lasts what the
/// session's cookie lasts: until the session's end when the session outlives the browser, else with the
/// browser.
/// </summary>
/// <remarks>
/// The handlers that know the live session mint the identity (<see cref="RateLimitIdentityGrant"/>): a
/// sign-in, a refresh that confirmed its session, the account bar. The session filter
/// (<see cref="FirstParty.FirstPartySessionResultFilter"/>) and the account bar write it; it is cleared
/// wherever the session's cookie is (<see cref="IdpSessionCookie.Delete"/>). Each host reads it with
/// <see cref="RateLimitIdentity.CookieOf"/>.
/// </remarks>
public static class RateLimitIdentityCookie
{
    /// <summary>Sets the cookie to the identity <paramref name="grant"/> carries.</summary>
    public static void Apply(HttpResponse response, RateLimitIdentityGrant grant)
    {
        response.Cookies.Append(RateLimitIdentity.CookieName, grant.Identity, IdpSessionCookie.BuildOptions(MaxAge(grant.CookieExpiresAt)));
    }

    /// <summary>Expires the cookie; only <see cref="IdpSessionCookie.Delete"/> calls it.</summary>
    internal static void Delete(HttpResponse response, IdentityProviderSettings settings)
    {
        response.Cookies.Delete(RateLimitIdentity.CookieName, IdpSessionCookie.BuildOptions(settings.IdpSessionLifetime));
    }

    /// <summary>
    /// The time left until <paramref name="sessionEnds"/>, rounded up to the second Max-Age counts in, so a
    /// sign-in's identity lasts exactly what its new sign-on cookie lasts; none for a browser-session cookie.
    /// The end is a UTC time, of UTC or unspecified kind (as the database gives it): the difference of ticks
    /// does not read the kind.
    /// </summary>
    private static TimeSpan? MaxAge(DateTime? sessionEnds)
    {
        if (sessionEnds is not { } end)
        {
            return null;
        }

        var left = end - DateTime.UtcNow;
        return left > TimeSpan.Zero ? TimeSpan.FromSeconds(Math.Ceiling(left.TotalSeconds)) : TimeSpan.Zero;
    }
}
