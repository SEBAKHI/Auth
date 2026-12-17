using System.Security.Cryptography;
using Auth.Shared.Authentication;
using Auth.Shared.RateLimiting;
using Microsoft.IdentityModel.Tokens;

namespace API_Gateway.Configuration;

/// <summary>
/// How the Auth API's platform scheme verifies an access token, as this process last fetched it over
/// the settings pull (OI-326 PR C): the issuer, audience and clock skew the scheme was built with, and
/// the public keys it accepts now. With it, the gateway verifies a token as the API does and counts its
/// holder on their own buckets. Without it (before the first pull, with no gateway token, or from an
/// API older than this gateway) every bucket counts the network, as before.
/// </summary>
/// <remarks>
/// Public values only: an RSA key here is a modulus and an exponent, and nothing on the channel or in
/// this process can sign.
/// </remarks>
public sealed class GatewayPlatformTokens
{
    private GatewayPlatformTokens(string issuer, string audience, TimeSpan clockSkew, IReadOnlyList<RsaSecurityKey> keys)
    {
        Issuer = issuer;
        Audience = audience;
        ClockSkew = clockSkew;
        Keys = keys;
        ValidationParameters = Parameters(issuer, audience, clockSkew, keys);
        ValidationParameters.ValidTypes = AccessTokenTypes.Accepted;
        IdentityValidationParameters = Parameters(issuer, RateLimitIdentity.Audience, clockSkew, keys);
        IdentityValidationParameters.ValidTypes = [RateLimitIdentity.TokenType];
    }

    /// <summary>The issuer the API's platform scheme was built with.</summary>
    public string Issuer { get; }

    /// <summary>The platform's audience, which no application's, delegated, machine or logout token carries.</summary>
    public string Audience { get; }

    /// <summary>The clock skew the API's platform scheme was built with.</summary>
    public TimeSpan ClockSkew { get; }

    /// <summary>The public keys a platform token may be signed with now; never empty.</summary>
    public IReadOnlyList<RsaSecurityKey> Keys { get; }

    /// <summary>
    /// The validation parameters of the API's platform scheme (<c>AccessTokenValidation.Platform</c>)
    /// for these values: RS256 only, issuer, audience and lifetime validated with this skew, an access
    /// token's type, a signed token with an expiry, and the keys whose kid is the token's, or every key when
    /// none is. Built once for each set this process fetches, and only read after.
    /// </summary>
    public TokenValidationParameters ValidationParameters { get; }

    /// <summary>
    /// The rate-limit identity cookie's parameters (OI-326 PR D), as the API builds them
    /// (<c>AccessTokenValidation.IdentityCookie</c>): <see cref="ValidationParameters"/> with these same
    /// keys, under the identity's own audience and type. So a key this process drops, by a pull or by
    /// its lifetime (deviation row 482), verifies no identity either.
    /// </summary>
    public TokenValidationParameters IdentityValidationParameters { get; }

    /// <summary>
    /// What a pull makes of the fetched section, given what this process holds.
    /// </summary>
    /// <returns>
    /// What this process holds after the pull: none when the section is absent (an API older than this
    /// gateway, which verifies no one here) or holds no key; <paramref name="current"/> when it is
    /// unusable; else the fetched values.
    /// </returns>
    /// <param name="fetched">The section as fetched; null when the API sent none.</param>
    /// <param name="current">What this process holds now.</param>
    /// <param name="rejection">Why an unusable section was not applied; null when it was, or was absent.</param>
    public static GatewayPlatformTokens? Apply(GatewayPlatformTokensPayload? fetched, GatewayPlatformTokens? current, out string? rejection)
    {
        rejection = null;
        if (fetched is null)
        {
            // Whatever was held before: an API rolled back to an older build must not leave this
            // process keys it may since have retired. A pull that fails to parse never gets here.
            return null;
        }

        if (fetched.Keys is { Count: 0 })
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(fetched.Issuer) || string.IsNullOrWhiteSpace(fetched.Audience)
            || fetched.ClockSkew is not { } clockSkew || clockSkew < TimeSpan.Zero || fetched.Keys is null)
        {
            rejection = "the issuer, the audience, the clock skew or the key list is missing";
            return current;
        }

        var keys = new List<RsaSecurityKey>(fetched.Keys.Count);
        foreach (var key in fetched.Keys)
        {
            if (!TryReadKey(key, out var rsa))
            {
                rejection = $"key {keys.Count + 1} of {fetched.Keys.Count} is not a kid, a modulus and an exponent";
                return current;
            }

            keys.Add(rsa);
        }

        var applied = new GatewayPlatformTokens(fetched.Issuer, fetched.Audience, clockSkew, keys);
        return current is not null && current.IsTheSameAs(applied) ? current : applied;
    }

    /// <summary>Whether <paramref name="other"/> holds the same issuer, audience, skew and keys.</summary>
    public bool IsTheSameAs(GatewayPlatformTokens? other) =>
        other is not null
        && string.Equals(Issuer, other.Issuer, StringComparison.Ordinal)
        && string.Equals(Audience, other.Audience, StringComparison.Ordinal)
        && ClockSkew == other.ClockSkew
        && Keys.Count == other.Keys.Count
        && Keys.Zip(other.Keys).All(pair =>
            string.Equals(pair.First.KeyId, pair.Second.KeyId, StringComparison.Ordinal)
            && pair.First.Parameters.Modulus.AsSpan().SequenceEqual(pair.Second.Parameters.Modulus)
            && pair.First.Parameters.Exponent.AsSpan().SequenceEqual(pair.Second.Parameters.Exponent));

    /// <summary>
    /// The parameters of the API's platform scheme for these values: RS256 only, issuer, audience and
    /// lifetime validated with this skew, a signed token with an expiry, and the keys of the token's kid.
    /// </summary>
    private static TokenValidationParameters Parameters(
        string issuer, string audience, TimeSpan clockSkew, IReadOnlyList<RsaSecurityKey> keys) => new()
    {
        ValidateIssuer = true,
        ValidIssuer = issuer,
        ValidateAudience = true,
        ValidAudience = audience,
        ValidateLifetime = true,
        ClockSkew = clockSkew,
        RequireExpirationTime = true,
        RequireSignedTokens = true,
        ValidateIssuerSigningKey = true,
        ValidAlgorithms = ["RS256"],
        IssuerSigningKeyResolver = (_, _, kid, _) => ResolveKeys(keys, kid),
    };

    /// <summary>The keys of the token's kid, or, when none is, every key: the API's own rule.</summary>
    private static IEnumerable<SecurityKey> ResolveKeys(IReadOnlyList<RsaSecurityKey> keys, string? kid)
    {
        var match = keys.Where(key => string.Equals(key.KeyId, kid, StringComparison.Ordinal)).ToArray();
        return match.Length > 0 ? match : keys;
    }

    private static bool TryReadKey(GatewayVerificationKeyPayload? key, out RsaSecurityKey rsa)
    {
        rsa = null!;
        if (key is null || string.IsNullOrWhiteSpace(key.Kid) || string.IsNullOrWhiteSpace(key.N) || string.IsNullOrWhiteSpace(key.E))
        {
            return false;
        }

        try
        {
            var parameters = new RSAParameters
            {
                Modulus = Base64UrlEncoder.DecodeBytes(key.N),
                Exponent = Base64UrlEncoder.DecodeBytes(key.E),
            };
            if (parameters.Modulus.Length == 0 || parameters.Exponent.Length == 0)
            {
                return false;
            }

            rsa = new RsaSecurityKey(parameters) { KeyId = key.Kid };
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

/// <summary>
/// The wire shape of the platform section, every field optional: the sender may be an older build,
/// and <see cref="GatewayPlatformTokens.Apply"/> decides what a missing field means.
/// </summary>
public sealed record GatewayPlatformTokensPayload(
    string? Issuer,
    string? Audience,
    TimeSpan? ClockSkew,
    IReadOnlyList<GatewayVerificationKeyPayload?>? Keys);

/// <summary>One public RSA key as fetched: its id, modulus and exponent (base64url).</summary>
public sealed record GatewayVerificationKeyPayload(string? Kid, string? N, string? E);
