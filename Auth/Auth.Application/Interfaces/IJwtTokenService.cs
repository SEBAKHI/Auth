using Auth.Domain.Entities;

namespace Auth.Application.Interfaces;

/// <summary>
/// Interface for JWT token generation and validation.
/// </summary>
public interface IJwtTokenService
{
    /// <summary>
    /// Generates an access token for a user.
    /// </summary>
    /// <param name="user">The user to generate a token for.</param>
    /// <param name="permissions">The user's effective permissions.</param>
    /// <param name="roles">The user's roles.</param>
    /// <param name="authentication">
    /// How the session was authenticated and what it must still prove: written as
    /// <c>amr</c> (a JSON array, even with one value) and <c>auth_time</c> (a number)
    /// together, or neither; and <c>mfa_req</c> only while platform authority is
    /// withheld. Required: an application token passes
    /// <see cref="AccessTokenAuthentication.Unrecorded"/>.
    /// </param>
    /// <param name="sessionId">Optional stable login-session id, emitted as the "sid" claim.</param>
    /// <param name="organizationPermissions">
    /// Organization-scoped permission codes from the user's membership roles,
    /// emitted as "org_perm" claims ("{organizationId}:{code}").
    /// </param>
    /// <param name="audience">
    /// The token's intended audience (the "aud" claim). When null, the platform
    /// default is used. The authorization-code flow passes the requesting app's
    /// client id so a token minted for one app is not accepted by another.
    /// </param>
    /// <param name="scope">
    /// The scopes granted to the application, space-delimited, emitted as ONE
    /// "scope" claim (RFC 9068 §2.2.3). Null or empty for platform tokens, which
    /// carry no "scope" claim.
    /// </param>
    /// <param name="organization">
    /// The single organization to name in <c>org_id</c> and <c>org_name</c>, from
    /// <see cref="ITokenClaimsResolver"/>; null emits neither claim. Every mint
    /// site passes it, the refresh included, or the claims vanish at the first
    /// refresh.
    /// </param>
    /// <returns>The JWT access token.</returns>
    string GenerateAccessToken(
        User user,
        IEnumerable<string> permissions,
        IEnumerable<string> roles,
        AccessTokenAuthentication authentication,
        Guid? sessionId = null,
        IEnumerable<(Guid OrganizationId, string Code)>? organizationPermissions = null,
        string? audience = null,
        string? scope = null,
        TokenOrganization? organization = null);

    /// <summary>
    /// Mints the token-exchange grant's access token (RFC 8693, OI-293): an application access
    /// token exactly as <see cref="GenerateAccessToken"/> mints one for <paramref name="audience"/>
    /// (no <c>amr</c> or <c>auth_time</c>), plus <c>act</c>, a JSON object whose one member
    /// <c>sub</c> is <paramref name="actor"/> (RFC 8693 §4.1), plus
    /// <c>delegated_requests_per_minute</c> when <paramref name="requestsPerMinutePerPerson"/> has
    /// a value, and expiring at <paramref name="expiresAtUtc"/> rather than after the configured
    /// lifetime.
    /// </summary>
    /// <param name="user">The person the token acts for.</param>
    /// <param name="claims">The person's authority in <paramref name="audience"/>, from <see cref="ITokenClaimsResolver"/>.</param>
    /// <param name="sessionId">The person's session in the acting application, written as <c>sid</c>.</param>
    /// <param name="audience">The target application's code.</param>
    /// <param name="scope">The granted scopes, space-delimited.</param>
    /// <param name="actor">The acting application's code.</param>
    /// <param name="expiresAtUtc">The token's <c>exp</c>; after now.</param>
    /// <param name="requestsPerMinutePerPerson">
    /// The pair's rate limit (OI-309), written top-level as the JSON number
    /// <see cref="Auth.Domain.Constants.JwtClaimNames.DelegatedRequestsPerMinute"/>; null writes no
    /// claim (no limit). Required, never optional: every caller states it.
    /// </param>
    string GenerateDelegatedAccessToken(
        User user,
        TokenClaims claims,
        Guid sessionId,
        string audience,
        string scope,
        string actor,
        DateTime expiresAtUtc,
        int? requestsPerMinutePerPerson);

    /// <summary>
    /// The audience of the platform's own tokens as this service mints them, which is the value
    /// the platform scheme validates them with: the startup value, whatever a saved setting not
    /// yet applied says.
    /// </summary>
    string PlatformAudience { get; }

    /// <summary>
    /// Mints a machine access token (OI-128) for the application whose code is
    /// <paramref name="clientId"/>: header <c>typ: at+jwt</c> (RFC 9068), RS256 under the same
    /// signing key as every other access token, and only the claims <c>iss</c>, <c>sub</c> and
    /// <c>client_id</c> (both the code), <c>aud</c> (<c>MachineClients.Audience</c>),
    /// <c>scope</c>, <c>jti</c>, <c>iat</c> and <c>exp</c>. No user, session, role, permission
    /// or organization claim. Lives <c>MachineClients.AccessTokenLifetime</c>.
    /// </summary>
    /// <param name="clientId">The application code.</param>
    /// <param name="scopes">The granted machine scopes; never empty.</param>
    string GenerateMachineAccessToken(string clientId, IReadOnlyCollection<string> scopes);

    /// <summary>
    /// Mints a logout token (OpenID Connect Back-Channel Logout 1.0 §2.4, OI-155 PR B2) telling
    /// the application whose code is <paramref name="audience"/> that the session
    /// <paramref name="sessionId"/> ended: header <c>typ: logout+jwt</c>, RS256 under the current
    /// signing key, and the claims <c>iss</c>, <c>aud</c>, <c>iat</c>, <c>exp</c> (<c>iat</c> +
    /// <c>BackchannelLogoutTokens.TokenLifetime</c>), a new <c>jti</c>, <c>sub</c> (the user id, as in
    /// the access token), <c>sid</c> (the session id, the <c>sid</c> of that session's access
    /// tokens) and <c>events</c>. Never <c>nonce</c>. A new token on every call, so every delivery
    /// attempt carries its own <c>jti</c>.
    /// </summary>
    /// <param name="audience">The application code.</param>
    /// <param name="subject">The user id.</param>
    /// <param name="sessionId">The ended session.</param>
    string GenerateLogoutToken(string audience, Guid subject, Guid sessionId);

    /// <summary>
    /// Mints a rate-limit identity (OI-326 PR D): the person a live sign-on session names, for the two
    /// hosts to count that person on their own buckets where no bearer token reaches. Header
    /// <c>typ: rl+jwt</c>, RS256 under the current signing key, and only the claims <c>iss</c> (the
    /// issuer the schemes were built with), <c>aud</c> (an audience no scheme accepts), <c>sub</c> (the
    /// user id, as in the access token) and <c>exp</c>: the earlier of the session's end and the end of
    /// an access token minted now, so it outlives a session ended on the server no longer than the
    /// session's access tokens do. It authenticates nothing.
    /// </summary>
    /// <param name="subject">The user id.</param>
    /// <param name="sessionEndsAtUtc">
    /// The session's absolute end, in UTC. A time of unspecified kind is read as UTC, as every time the
    /// database holds is.
    /// </param>
    string GenerateRateLimitIdentity(Guid subject, DateTime sessionEndsAtUtc);

    /// <summary>
    /// Generates a cryptographically secure random opaque value. Despite the name, it mints
    /// every opaque bearer value this server issues: refresh tokens, authorization codes, the
    /// IdP session token, two-factor challenge tokens and external-login nonces.
    /// </summary>
    /// <returns>
    /// 64 lowercase hex characters (32 random bytes): no character a URL, a cookie or a
    /// firewall rule treats as special.
    /// </returns>
    /// <remarks>
    /// The token's stored fingerprint is computed with <see cref="ICredentialHasher.Hash"/>
    /// for secure storage in the database. Callers and clients treat the value as opaque and
    /// never depend on its length or alphabet.
    /// </remarks>
    string GenerateRefreshToken();

    /// <summary>
    /// Gets the token ID (jti) from a token without full validation.
    /// </summary>
    /// <param name="token">The JWT token.</param>
    /// <returns>The token ID or null if not found.</returns>
    string? GetTokenId(string token);

    /// <summary>
    /// Gets the user ID from a token without full validation.
    /// </summary>
    /// <param name="token">The JWT token.</param>
    /// <returns>The user ID or null if not found.</returns>
    Guid? GetUserId(string token);

    /// <summary>
    /// Gets the token expiration time without full validation.
    /// </summary>
    /// <param name="token">The JWT token.</param>
    /// <returns>The expiration time (UTC) or null if not found.</returns>
    DateTime? GetTokenExpiry(string token);

    /// <summary>
    /// Gets the JWKS (JSON Web Key Set) for public key distribution.
    /// </summary>
    /// <returns>The JWKS as a JSON string.</returns>
    string GetJwks();

    /// <summary>
    /// Gets the public key in PEM format.
    /// </summary>
    /// <returns>The public key PEM string.</returns>
    string GetPublicKeyPem();
}
