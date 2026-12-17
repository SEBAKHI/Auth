using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Auth.Application.Interfaces;
using Auth.Application.Configuration;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Shared.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Auth.Infrastructure.Authentication;

/// <summary>
/// JWT token service implementation using RS256 (asymmetric) signing.
/// Supports JWKS endpoint for external token validation.
/// </summary>
public class JwtTokenService : IJwtTokenService, IDisposable
{
    private readonly JwtSettings _settings;
    private readonly IOptionsMonitor<JwtSettings>? _liveSettings;
    private readonly TimeProvider _clock;
    private readonly RSA? _ownedRsa;
    private readonly JwtSecurityTokenHandler _tokenHandler;
    private bool _disposed;

    /// <summary>
    /// Over the keys the "key material validation" step loaded (S12): this service never loads a
    /// key itself, so what that step checked is exactly what signs, and a keyring change reaches
    /// the signer through <paramref name="signingKeys"/>.
    /// </summary>
    public JwtTokenService(
        JwtSettings settings,
        ISigningKeyMaterial signingKeys,
        IOptionsMonitor<JwtSettings>? liveSettings = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(signingKeys);

        _settings = settings;
        _liveSettings = liveSettings;
        // The clock the rate-limit identity's end is read from; the system's but in a test.
        _clock = clock ?? TimeProvider.System;
        SigningKeys = signingKeys;
        _tokenHandler = new JwtSecurityTokenHandler();
    }

    /// <summary>
    /// Over an RSA key loaded elsewhere, bypassing <see cref="SigningKeyLoader"/>'s checks: lets a
    /// test hold a key the loader refuses (a public-only one) and prove the readiness probe fails
    /// on it. The service owns <paramref name="rsa"/> and disposes it.
    /// </summary>
    internal JwtTokenService(JwtSettings settings, RSA rsa, IOptionsMonitor<JwtSettings>? liveSettings = null)
        : this(settings, SigningKeyRing.Single(rsa, settings.KeyId, new SigningKeySource(SigningKeyLoader.PemKey, PlainText: true)), liveSettings)
    {
        _ownedRsa = rsa;
    }

    /// <summary>
    /// The keys this service signs with and publishes, and the ones every validator resolves its
    /// keys from (S12): the bearer schemes, revocation, introspection and the readiness probe.
    /// </summary>
    public ISigningKeyMaterial SigningKeys { get; }

    /// <inheritdoc />
    public string PlatformAudience => _settings.Audience;

    /// <inheritdoc />
    public string GenerateAccessToken(
        User user,
        IEnumerable<string> permissions,
        IEnumerable<string> roles,
        AccessTokenAuthentication authentication,
        Guid? sessionId = null,
        IEnumerable<(Guid OrganizationId, string Code)>? organizationPermissions = null,
        string? audience = null,
        string? scope = null,
        TokenOrganization? organization = null) =>
        // Lifetime is read live so a settings change applies to the next issued token without a
        // restart.
        MintAccessToken(
            user, permissions, roles, authentication, sessionId, organizationPermissions, audience, scope, organization,
            actor: null,
            expiresAtUtc: DateTime.UtcNow.Add((_liveSettings?.CurrentValue ?? _settings).AccessTokenLifetime),
            delegatedRequestsPerMinute: null);

    /// <inheritdoc />
    public string GenerateDelegatedAccessToken(
        User user,
        TokenClaims claims,
        Guid sessionId,
        string audience,
        string scope,
        string actor,
        DateTime expiresAtUtc,
        int? requestsPerMinutePerPerson)
    {
        ArgumentNullException.ThrowIfNull(claims);
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);

        return MintAccessToken(
            user, claims.Permissions, claims.RoleCodes, AccessTokenAuthentication.Unrecorded, sessionId,
            claims.OrganizationPermissions, audience, scope, claims.Organization, actor, expiresAtUtc,
            requestsPerMinutePerPerson);
    }

    /// <summary>
    /// The one mint of every user access token: <see cref="GenerateAccessToken"/> and
    /// <see cref="GenerateDelegatedAccessToken"/> differ only in <paramref name="actor"/> and
    /// <paramref name="delegatedRequestsPerMinute"/>, and in where <paramref name="expiresAtUtc"/>
    /// comes from.
    /// </summary>
    private string MintAccessToken(
        User user,
        IEnumerable<string> permissions,
        IEnumerable<string> roles,
        AccessTokenAuthentication authentication,
        Guid? sessionId,
        IEnumerable<(Guid OrganizationId, string Code)>? organizationPermissions,
        string? audience,
        string? scope,
        TokenOrganization? organization,
        string? actor,
        DateTime expiresAtUtc,
        int? delegatedRequestsPerMinute)
    {
        var claims = new List<Claim>
        {
            new(JwtClaimNames.Subject, user.Id.ToString()),
            new(JwtClaimNames.Email, user.Email),
            new(JwtClaimNames.JwtId, Guid.NewGuid().ToString()),
            new(JwtClaimNames.IssuedAt, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64),
        };

        // The name claims only where there is a name (OI-215): an account may have
        // none, and a blank claim, or a lone space, is a value a relying party would
        // show. A blank part is left out, never passed on (a null value throws).
        AddWhenPresent(claims, JwtClaimNames.Name, user.GetFullName());
        AddWhenPresent(claims, JwtClaimNames.GivenName, user.FirstName);
        AddWhenPresent(claims, JwtClaimNames.FamilyName, user.LastName);

        // Stable session identifier, constant across access-token refreshes.
        if (sessionId.HasValue)
        {
            claims.Add(new Claim(JwtClaimNames.Sid, sessionId.Value.ToString()));
        }

        // Add preferred language if set
        if (!string.IsNullOrEmpty(user.PreferredLanguage))
        {
            claims.Add(new Claim(JwtClaimNames.Locale, user.PreferredLanguage));
        }

        // Add timezone if set
        if (!string.IsNullOrEmpty(user.TimeZone))
        {
            claims.Add(new Claim(JwtClaimNames.TimeZone, user.TimeZone));
        }

        // Add theme if set
        if (!string.IsNullOrEmpty(user.Theme))
        {
            claims.Add(new Claim(JwtClaimNames.Theme, user.Theme));
        }

        // Add roles as individual claims
        foreach (var role in roles)
        {
            claims.Add(new Claim(JwtClaimNames.Roles, role));
        }

        // Add permissions as individual claims
        foreach (var permission in permissions)
        {
            claims.Add(new Claim(JwtClaimNames.Permissions, permission));
        }

        // Organization-scoped permissions ("{orgId}:{code}") let the gate
        // authorize org endpoints per organization without a database hit.
        if (organizationPermissions != null)
        {
            foreach (var (organizationId, code) in organizationPermissions)
            {
                claims.Add(new Claim(JwtClaimNames.OrgPermissions, $"{organizationId}:{code}"));
            }
        }

        // The one organization this application's delegated grants come from,
        // as two plain strings. Never one without the other.
        if (organization is not null)
        {
            claims.Add(new Claim(JwtClaimNames.OrgId, organization.Id.ToString()));
            claims.Add(new Claim(JwtClaimNames.OrgName, organization.Name));
        }

        // The application's grant, as ONE claim holding the space-delimited
        // string (RFC 9068 §2.2.3). One claim per scope would serialize as a JSON
        // array, which is not what a resource server reading "scope" expects.
        if (!string.IsNullOrEmpty(scope))
        {
            claims.Add(new Claim(JwtClaimNames.Scope, scope));
        }

        // What a platform administrator's session must still prove, only while
        // its platform permissions and roles are withheld.
        if (authentication.Requirement != MfaRequirement.None)
        {
            claims.Add(new Claim(JwtClaimNames.MfaRequirement, authentication.Requirement.ToClaimValue()));
        }

        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Claims = PayloadClaims(authentication, actor, delegatedRequestsPerMinute),
            // Issuer/audience stay on the startup snapshot: validation captured
            // them at boot, and issuing with newer values would break every new
            // token. The key is the key set's current one at this moment (S12).
            Expires = expiresAtUtc,
            NotBefore = DateTime.UtcNow,
            IssuedAt = DateTime.UtcNow,
            Issuer = _settings.Issuer,
            // Per-app audience for the authorization-code flow; the platform
            // default for direct first-party logins (console/accounts).
            Audience = string.IsNullOrEmpty(audience) ? _settings.Audience : audience,
            // Read at sign time, never captured: whatever key is current now signs.
            SigningCredentials = SigningKeys.Current
        };

        var token = _tokenHandler.CreateToken(tokenDescriptor);
        return _tokenHandler.WriteToken(token);
    }

    /// <summary>The <c>typ</c> header of a machine access token (RFC 9068 §2.1).</summary>
    public const string MachineAccessTokenType = "at+jwt";

    /// <inheritdoc />
    public string GenerateMachineAccessToken(string clientId, IReadOnlyCollection<string> scopes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        if (scopes.Count == 0)
        {
            throw new ArgumentException("A machine token carries at least one scope.", nameof(scopes));
        }

        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            TokenType = MachineAccessTokenType,
            // Issuer from the startup snapshot, as for every other access token: the schemes
            // captured it at boot. The key is the key set's current one, read at sign time.
            Issuer = _settings.Issuer,
            Audience = MachineClients.Audience,
            IssuedAt = now,
            Expires = now.Add(MachineClients.AccessTokenLifetime),
            Claims = new Dictionary<string, object>
            {
                [JwtClaimNames.Subject] = clientId,
                [JwtClaimNames.ClientId] = clientId,
                // One space-delimited string (RFC 9068 §2.2.3), as on application tokens.
                [JwtClaimNames.Scope] = string.Join(' ', scopes),
                [JwtClaimNames.JwtId] = Guid.NewGuid().ToString(),
            },
            SigningCredentials = SigningKeys.Current
        };

        // The JSON handler, not _tokenHandler: it writes the typ header from the descriptor, and
        // with default times off it writes exactly iat and exp, and no nbf the claim list does
        // not name.
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
    }

    /// <inheritdoc />
    public string GenerateLogoutToken(string audience, Guid subject, Guid sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);

        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            TokenType = BackchannelLogoutTokens.TokenType,
            Issuer = _settings.Issuer,
            Audience = audience,
            IssuedAt = now,
            Expires = now.Add(BackchannelLogoutTokens.TokenLifetime),
            Claims = new Dictionary<string, object>
            {
                [JwtClaimNames.Subject] = subject.ToString(),
                [JwtClaimNames.Sid] = sessionId.ToString(),
                [JwtClaimNames.JwtId] = Guid.NewGuid().ToString(),
                // A JSON object whose one member names the event and holds an empty object (§2.4).
                [JwtClaimNames.Events] = new Dictionary<string, object>
                {
                    [BackchannelLogoutTokens.EventType] = new Dictionary<string, object>()
                },
            },
            SigningCredentials = SigningKeys.Current
        };

        // As for the machine token: the JSON handler writes typ from the descriptor, and with
        // default times off exactly iat and exp, no nbf.
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
    }

    /// <inheritdoc />
    public string GenerateRateLimitIdentity(Guid subject, DateTime sessionEndsAtUtc)
    {
        // A time read from the database has no kind, and the handler would read it as local time.
        var sessionEnds = sessionEndsAtUtc.Kind == DateTimeKind.Local
            ? sessionEndsAtUtc.ToUniversalTime()
            : DateTime.SpecifyKind(sessionEndsAtUtc, DateTimeKind.Utc);

        // No longer than an access token minted now lives, read live as the access token reads it:
        // a session ended on the server, or an account locked, stops counting as its person as soon
        // as its access tokens stop working.
        var accessTokenEnds = _clock.GetUtcNow().UtcDateTime.Add((_liveSettings?.CurrentValue ?? _settings).AccessTokenLifetime);

        var descriptor = new SecurityTokenDescriptor
        {
            TokenType = RateLimitIdentity.TokenType,
            // The startup issuer, as for every other token: the schemes were built with it, and the
            // gateway verifies with what the platform scheme sends it.
            Issuer = _settings.Issuer,
            Audience = RateLimitIdentity.Audience,
            Expires = sessionEnds < accessTokenEnds ? sessionEnds : accessTokenEnds,
            Claims = new Dictionary<string, object>
            {
                [JwtClaimNames.Subject] = subject.ToString(),
            },
            SigningCredentials = SigningKeys.Current
        };

        // As for the machine token: the JSON handler writes typ from the descriptor, and with
        // default times off exactly exp, with no iat or nbf the claim list does not name.
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
    }

    /// <summary>
    /// The access token's payload members that are not plain strings: <see cref="AuthenticationClaims"/>,
    /// and <c>act</c> when an actor is named (RFC 8693 §4.1: a JSON object whose <c>sub</c> names
    /// the acting party; through the payload dictionary, as <c>amr</c>, because a subject
    /// <see cref="Claim"/> would serialize as a string). With an actor and a rate limit, also
    /// <c>delegated_requests_per_minute</c> (OI-309), a JSON number, top-level beside <c>act</c>:
    /// RFC 8693 keeps <c>act</c> for the actor's identity. Null when there are none.
    /// </summary>
    private static Dictionary<string, object>? PayloadClaims(
        AccessTokenAuthentication authentication, string? actor, int? delegatedRequestsPerMinute)
    {
        var claims = AuthenticationClaims(authentication);
        if (string.IsNullOrEmpty(actor))
        {
            return claims;
        }

        claims ??= [];
        claims[JwtClaimNames.Act] = new Dictionary<string, object> { [JwtClaimNames.Subject] = actor };
        if (delegatedRequestsPerMinute is { } limit)
        {
            // An int, not a string: the payload dictionary writes it as a JSON number.
            claims[JwtClaimNames.DelegatedRequestsPerMinute] = limit;
        }

        return claims;
    }

    /// <summary>
    /// <c>amr</c> and <c>auth_time</c>, or nothing. Written through the payload
    /// dictionary, not as subject claims: one <see cref="Claim"/> serializes as a
    /// plain string, and <c>amr</c> must be a JSON array even with one value
    /// (OIDC Core §2). The two are emitted together or not at all, so a token never
    /// claims an authentication time for methods it cannot name, or the reverse. An
    /// empty <c>amr</c> (a set no registered value describes) is left out.
    /// </summary>
    private static Dictionary<string, object>? AuthenticationClaims(AccessTokenAuthentication authentication)
    {
        if (!authentication.IsRecorded)
        {
            return null;
        }

        var claims = new Dictionary<string, object>
        {
            [JwtClaimNames.AuthTime] = authentication.AuthTime!.Value.ToUnixTimeSeconds(),
        };

        var amr = authentication.Methods.ToAmrValues();
        if (amr.Count > 0)
        {
            claims[JwtClaimNames.Amr] = amr.ToArray();
        }

        return claims;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Lowercase hex, because these values travel through redirect URLs, cookies and form
    /// bodies, past filters this server does not own. Standard base64 always ended in "=="
    /// (64 bytes leave one byte over), and a web application firewall that decodes before
    /// it matches can refuse an authorization redirect carrying it: percent-encoding does
    /// not help. base64url still carries "-",
    /// which pairs into "--" (an SQL comment signature) in about 2% of 86-character values,
    /// so a strict firewall would refuse those at random. Hex has no punctuation at all.
    /// <para>
    /// 32 bytes is 256 bits, well past the 2^-160 guessing bound RFC 6749 §10.10 recommends,
    /// and 64 characters is shorter than the 88 of the old format, so anything sized for an
    /// old value holds a new one. Every consumer looks the value up by an HMAC of its exact
    /// text, so values issued before this change stay valid, and so do these after a rollback.
    /// </para>
    /// </remarks>
    public string GenerateRefreshToken()
    {
        return Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    }

    /// <inheritdoc />
    public string? GetTokenId(string token)
    {
        try
        {
            var jwtToken = _tokenHandler.ReadJwtToken(token);
            return jwtToken.Id;
        }
        catch
        {
            return null;
        }
    }

    /// <inheritdoc />
    public Guid? GetUserId(string token)
    {
        try
        {
            var jwtToken = _tokenHandler.ReadJwtToken(token);
            var subClaim = jwtToken.Claims.FirstOrDefault(c => c.Type == JwtClaimNames.Subject);

            if (subClaim != null && Guid.TryParse(subClaim.Value, out var userId))
            {
                return userId;
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Every published key, the current one first. The members, their order and the indented
    /// format are what relying parties have parsed since the first release: the body of one key is
    /// byte for byte what it was before the key set (JwksCompatibilityGoldenTests).
    /// </remarks>
    public string GetJwks()
    {
        var keys = SigningKeys.PublishedKeys(DateTimeOffset.UtcNow)
            .Select(key =>
            {
                var parameters = PublicParameters(key);
                return new Dictionary<string, object>
                {
                    ["kty"] = "RSA",
                    ["use"] = "sig",
                    ["alg"] = "RS256",
                    ["kid"] = key.KeyId,
                    ["n"] = Base64UrlEncode(parameters.Modulus!),
                    ["e"] = Base64UrlEncode(parameters.Exponent!)
                };
            })
            .ToArray();

        var jwks = new Dictionary<string, object>
        {
            ["keys"] = keys
        };

        return JsonSerializer.Serialize(jwks, new JsonSerializerOptions
        {
            WriteIndented = true
        });
    }

    /// <inheritdoc />
    /// <remarks>
    /// The current key only. A relying party that pins this file breaks when the key changes; the
    /// JWKS is what lists every key a token may be signed with.
    /// </remarks>
    public string GetPublicKeyPem()
    {
        using var current = RSA.Create(PublicParameters(SigningKeys.PublishedKeys(DateTimeOffset.UtcNow)[0]));
        var publicKey = current.ExportRSAPublicKey();
        var base64 = Convert.ToBase64String(publicKey);
        var pem = new StringBuilder();
        pem.AppendLine("-----BEGIN RSA PUBLIC KEY-----");

        for (var i = 0; i < base64.Length; i += 64)
        {
            pem.AppendLine(base64.Substring(i, Math.Min(64, base64.Length - i)));
        }

        pem.AppendLine("-----END RSA PUBLIC KEY-----");
        return pem.ToString();
    }

    /// <inheritdoc />
    public DateTime? GetTokenExpiry(string token)
    {
        try
        {
            var jwtToken = _tokenHandler.ReadJwtToken(token);
            var expiry = jwtToken.ValidTo;
            return expiry == DateTime.MinValue ? null : expiry;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The public half of <paramref name="key"/>, whether it holds an RSA instance or bare parameters.</summary>
    private static RSAParameters PublicParameters(RsaSecurityKey key) =>
        key.Rsa?.ExportParameters(false)
        ?? new RSAParameters { Modulus = key.Parameters.Modulus, Exponent = key.Parameters.Exponent };

    private static string Base64UrlEncode(byte[] input)
    {
        return Convert.ToBase64String(input)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static void AddWhenPresent(List<Claim> claims, string type, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            claims.Add(new Claim(type, value.Trim()));
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            // The loaded keys live as long as the process; only a key handed to the test
            // constructor belongs to this service.
            _ownedRsa?.Dispose();
            _disposed = true;
        }
        GC.SuppressFinalize(this);
    }
}
