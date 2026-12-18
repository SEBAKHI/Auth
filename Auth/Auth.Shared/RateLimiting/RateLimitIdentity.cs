using Microsoft.AspNetCore.Http;

namespace Auth.Shared.RateLimiting;

/// <summary>
/// Marks an API action that reads the rate-limit identity cookie (OI-326 PR D): one of the five
/// <see cref="RateLimitIdentity.Endpoints"/>. The API reads this from the matched endpoint; the gateway,
/// which reads none of the API's endpoints, reads the list. A guard keeps the two equal, in both directions.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ReadsRateLimitIdentityAttribute : Attribute;

/// <summary>
/// The rate-limit identity cookie (OI-326 PR D, the owner's decision of 2026-12-16, deviation row 483): a
/// JWS the API signs with its platform signing key, which names the person of a live sign-on session
/// (<c>sub</c>) until the earlier of the session's end and an access token's lifetime (<c>exp</c>); the sign-in,
/// the refresh that confirms the session and the account bar give it again. Both hosts verify it as the
/// API's platform scheme verifies a token (its issuer, its keys, RS256, its clock skew), under an audience
/// and a type of its own, and count its holder on their own partitions on the <see cref="Endpoints"/>, where
/// no bearer token reaches.
/// </summary>
/// <remarks>
/// <para>
/// Never a credential: no bearer scheme accepts its audience, the userinfo and machine schemes refuse its
/// type, and it is read on the five endpoints alone, to choose a bucket and nothing else.
/// </para>
/// <para>
/// The five are anonymous, so they count on the network (invariant I1, <see cref="RateLimitSubject"/>);
/// counting a verified holder on themselves there is the exception the owner accepted, whose cost is Q1's:
/// the owner of many accounts sends more from one address. Nothing on them can be guessed: each takes a
/// 256-bit sign-on cookie or refresh token. <c>authorize</c> and <c>authorize/resume</c> are not among them:
/// the API counts the pending requests they store and the codes they issue in their handler (PR E, R1).
/// </para>
/// </remarks>
public static class RateLimitIdentity
{
    /// <summary>The cookie's name, with the sign-on cookie's attributes: host-only, HttpOnly, Secure, SameSite=Lax.</summary>
    public const string CookieName = "auth_rl";

    /// <summary>The audience the identity carries, which no scheme of the API accepts.</summary>
    public const string Audience = "urn:authsystem:rate-limit-identity";

    /// <summary>The <c>typ</c> header the identity carries, and the only one its verification accepts.</summary>
    public const string TokenType = "rl+jwt";

    /// <summary>The endpoints where the cookie is read: the account bar, sign-out at both methods, the refresh and the cookie sign-out.</summary>
    public static IReadOnlyList<NetworkCountedEndpoint> Endpoints { get; } =
    [
        AccountBar,
        new("GET", "/api/v{version}/Auth/end-session"),
        new("POST", "/api/v{version}/Auth/end-session"),
        new("POST", "/api/v{version}/Auth/logout/cookie"),
        new("POST", "/api/v{version}/Auth/refresh"),
    ];

    /// <summary>The account bar, which every page of a linked application reads.</summary>
    private static NetworkCountedEndpoint AccountBar => new("GET", "/api/v{version}/Auth/account-bar");

    private static readonly NetworkCountedEndpoints.Matcher[] Matchers =
        Endpoints.Select(entry => new NetworkCountedEndpoints.Matcher(entry)).ToArray();

    private static readonly NetworkCountedEndpoints.Matcher AccountBarMatcher = new(AccountBar);

    /// <summary>Whether <paramref name="request"/> reaches one of the <see cref="Endpoints"/>.</summary>
    public static bool IsReadOn(HttpRequest request) =>
        Matchers.Any(matcher => matcher.Matches(request.Method, request.Path.Value ?? string.Empty));

    /// <summary>Whether <paramref name="request"/> reads the account bar.</summary>
    public static bool IsAccountBar(HttpRequest request) =>
        AccountBarMatcher.Matches(request.Method, request.Path.Value ?? string.Empty);

    /// <summary>
    /// The cookie's value, or null when the request carries none. The one read of the cookie: each host asks
    /// it only for a request to one of the <see cref="Endpoints"/>.
    /// </summary>
    public static string? CookieOf(HttpRequest request) =>
        request.Cookies.TryGetValue(CookieName, out var value) && !string.IsNullOrEmpty(value) ? value : null;
}
