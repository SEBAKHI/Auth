using System.Text.RegularExpressions;
using Auth.Application.Configuration;
using Auth.Application.Validators.Rules;
using Auth.Domain.Constants;
using Auth.Infrastructure.Authentication;
using Auth.Shared.RateLimiting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Auth_API.Common.Authentication;

/// <summary>
/// The one builder of the API's access-token validation parameters, for every bearer scheme.
/// </summary>
/// <remarks>
/// Two hand-written copies of these parameters drift: the second one is the copy a key rotation
/// or an issuer change misses. So every scheme starts from the same base and differs only in the
/// audience rule and the token types; <see cref="BearerSchemeRegistration"/> is the only caller.
/// <para>
/// No profile holds a key. Each resolves the keys of the token in front of it from
/// <see cref="ISigningKeyMaterial"/> at that moment (S12), so a change of key reaches every scheme,
/// revocation, introspection and the readiness probe at once, and none can keep trusting a key the
/// set no longer holds.
/// </para>
/// </remarks>
public static class AccessTokenValidation
{
    /// <summary>
    /// The scheme that accepts an application's access token. Only the userinfo action names it:
    /// a token issued to an application opens that endpoint and nothing else.
    /// </summary>
    public const string UserInfoScheme = "OidcUserInfo";

    /// <summary>
    /// The scheme that accepts a machine access token (OI-128): one issued to an application's own
    /// server by the client_credentials grant. It runs only where a controller names it: the
    /// machine directory (OI-202) and the machine credential checks (OI-128 PR B).
    /// </summary>
    public const string MachineScheme = "MachineClient";

    /// <summary>The <c>typ</c> header a machine access token carries (RFC 9068 §2.1), and the only one accepted.</summary>
    public static readonly IReadOnlyList<string> MachineAccessTokenTypes = ["at+jwt"];

    /// <summary>
    /// The <c>typ</c> header values an application access token may carry. Today every access
    /// token is minted with <c>JWT</c>; the two RFC 9068 values are accepted ahead of the change
    /// that starts minting them.
    /// </summary>
    public static readonly IReadOnlyList<string> AppAccessTokenTypes = ["JWT", "at+jwt", "application/at+jwt"];

    private static readonly Regex CodeShape = new(
        SharedValidationRules.CodePattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// The platform scheme (the default): tokens issued to the console and the accounts app, whose
    /// audience is <c>Jwt:Audience</c>.
    /// </summary>
    public static TokenValidationParameters Platform(JwtSettings settings, ISigningKeyMaterial signingKeys)
    {
        // This scheme checks no typ, so a platform audience equal to the rate-limit identity's would let
        // the identity cookie through as a credential (OI-326 PR D). Refused when the schemes are built,
        // with a trailing slash too: the library matches an audience ignoring one.
        if (string.Equals(settings.Audience?.TrimEnd('/'), RateLimitIdentity.Audience, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Jwt:Audience must not be '{RateLimitIdentity.Audience}', the rate-limit identity's audience: " +
                "a platform token with it would be indistinguishable from the identity cookie.");
        }

        var parameters = Common(settings, signingKeys);
        parameters.ValidAudience = settings.Audience;
        return parameters;
    }

    /// <summary>
    /// The userinfo scheme: the same issuer, key, algorithm and lifetime rules as
    /// <see cref="Platform"/>, but the audience must be exactly one application code, and the
    /// token type one of <see cref="AppAccessTokenTypes"/>.
    /// </summary>
    public static TokenValidationParameters UserInfo(JwtSettings settings, ISigningKeyMaterial signingKeys)
    {
        var parameters = Common(settings, signingKeys);
        var platformAudience = settings.Audience;
        parameters.AudienceValidator = (audiences, _, _) => IsApplicationAudience(audiences, platformAudience);
        parameters.ValidTypes = AppAccessTokenTypes;
        return parameters;
    }

    /// <summary>
    /// The machine scheme: the same issuer, key, algorithm and lifetime rules as
    /// <see cref="Platform"/>, but the audience must be exactly <see cref="MachineClients.Audience"/>,
    /// the type <c>at+jwt</c>, and the token must name its client: a <c>client_id</c> equal to its
    /// <c>sub</c>, which is not GUID-shaped.
    /// </summary>
    public static TokenValidationParameters Machine(JwtSettings settings, ISigningKeyMaterial signingKeys)
    {
        var parameters = Common(settings, signingKeys);
        parameters.AudienceValidator = (audiences, token, _) => IsMachineAudience(audiences, token);
        parameters.ValidTypes = MachineAccessTokenTypes;
        return parameters;
    }

    /// <summary>
    /// The rate-limit identity cookie (OI-326 PR D): the same issuer, keys, algorithm and lifetime rules
    /// as <see cref="Platform"/>, but the audience must be exactly <see cref="RateLimitIdentity.Audience"/>
    /// and the type <see cref="RateLimitIdentity.TokenType"/>, which no scheme accepts. Not a scheme: the
    /// identity names the person a request counts on, and authenticates nothing. The gateway builds the same
    /// from what it pulls, and a guard holds the two equal.
    /// </summary>
    public static TokenValidationParameters IdentityCookie(JwtSettings settings, ISigningKeyMaterial signingKeys)
    {
        var parameters = Common(settings, signingKeys);
        parameters.ValidAudience = RateLimitIdentity.Audience;
        parameters.ValidTypes = [RateLimitIdentity.TokenType];
        return parameters;
    }

    /// <summary>
    /// True when <paramref name="audiences"/> is exactly the machine audience and the token's
    /// <c>client_id</c> is its <c>sub</c>. The second test rides on the audience rule because it is the
    /// one validator that sees the token; a token without <c>client_id</c>, or naming another client
    /// than its subject, is not a machine token whatever its audience says.
    /// </summary>
    private static bool IsMachineAudience(IEnumerable<string> audiences, SecurityToken token)
    {
        var list = audiences.Take(2).ToList();
        if (list.Count != 1 || !string.Equals(list[0], MachineClients.Audience, StringComparison.Ordinal))
        {
            return false;
        }

        // And its subject is never GUID-shaped: readers that take such a sub for a user id
        // (GetCurrentUserId, the permission handler, the blacklist middleware) must never see
        // a machine token as a user's.
        return token is JsonWebToken jwt
            && jwt.TryGetPayloadValue<string>(JwtClaimNames.ClientId, out var clientId)
            && !string.IsNullOrEmpty(clientId)
            && string.Equals(clientId, jwt.Subject, StringComparison.Ordinal)
            && !Guid.TryParse(jwt.Subject, out _);
    }

    /// <summary>
    /// True when <paramref name="audiences"/> holds exactly one value, shaped like an application
    /// code, that is not the platform audience. A token for two audiences, or for the platform,
    /// is refused: the first could be replayed at another application, the second is a console
    /// token that has <c>/auth/me</c> for this purpose.
    /// </summary>
    private static bool IsApplicationAudience(IEnumerable<string> audiences, string platformAudience)
    {
        var list = audiences.Take(2).ToList();
        if (list.Count != 1)
        {
            return false;
        }

        var audience = list[0];
        return audience.Length <= SharedValidationRules.CodeMaxLength
            && CodeShape.IsMatch(audience)
            && !string.Equals(audience, platformAudience, StringComparison.Ordinal);
    }

    /// <summary>
    /// The keys to try a token against: those of the set whose <c>kid</c> is the token's, or,
    /// when none is, every key the set accepts now. A token minted before key ids were compared
    /// (or with none) still verifies against a live key; a key outside the set verifies nothing.
    /// </summary>
    private static IEnumerable<SecurityKey> ResolveKeys(ISigningKeyMaterial signingKeys, string? kid, DateTimeOffset now)
    {
        var live = signingKeys.VerificationKeys(now);
        var match = live.Where(key => string.Equals(key.KeyId, kid, StringComparison.Ordinal)).ToArray();
        return match.Length > 0 ? match : live;
    }

    private static TokenValidationParameters Common(JwtSettings settings, ISigningKeyMaterial signingKeys) => new()
    {
        ValidateIssuer = true,
        ValidIssuer = settings.Issuer,
        ValidateAudience = true,
        ValidateLifetime = true,
        ClockSkew = settings.ClockSkew,
        RequireExpirationTime = true,
        RequireSignedTokens = true,
        ValidateIssuerSigningKey = true,
        // Pin RS256: never accept a token signed under a different algorithm.
        ValidAlgorithms = ["RS256"],
        // Read per token, never captured: the set decides which keys are live now.
        IssuerSigningKeyResolver = (_, _, kid, _) => ResolveKeys(signingKeys, kid, TimeProvider.System.GetUtcNow())
    };
}
