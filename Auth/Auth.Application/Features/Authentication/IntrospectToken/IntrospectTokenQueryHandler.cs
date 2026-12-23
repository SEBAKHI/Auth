using Auth.Application.Interfaces;
using Auth.Application.DTOs;
using Auth.Domain.Enums;
using Auth.Domain.Constants;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;
using System.Security.Claims;
using System.Text.Json;
using AppEntity = Auth.Domain.Entities.Application;

namespace Auth.Application.Features.Authentication.IntrospectToken;

/// <summary>
/// Handler for the introspect token query: an application's server asks about a token, and hears
/// <c>active: true</c> only for its own (OI-128 PR B, owner decision D-128-6 (a)).
/// </summary>
/// <remarks>
/// <para>
/// Active only for an access token issued to the caller (its single audience is the caller's
/// code, by the userinfo scheme's own validation) that no revocation reaches: the token's
/// <c>jti</c>, its session, and the person's sign-out of everything, the checks this platform's
/// own API applies (<see cref="IAccessTokenRevocationCheck"/>, the token-exchange grant's own
/// check); or for a refresh token of the caller's that is neither revoked nor expired, and
/// whose session has not ended: an ended session cannot renew (OI-114), so its token is not
/// active either, whether or not the token itself was revoked yet.
/// Every other token, a platform token included, is <c>{"active": false}</c> (RFC 7662 §2.2), so
/// the answer tells a caller nothing about tokens that are not its own.
/// </para>
/// <para>
/// The answer for an access token carries what the token itself carries; nothing is read from
/// the user's row. A token the token-exchange grant issued carries <c>act</c>, the application
/// acting for the person, and the answer carries it too (RFC 8693 §4.1, OI-293).
/// </para>
/// </remarks>
public class IntrospectTokenQueryHandler : IRequestHandler<IntrospectTokenQuery, ErrorOr<IntrospectTokenResponse>>
{
    private readonly IApplicationAccessTokenValidator _applicationTokens;
    private readonly IApplicationRepository _applicationRepository;
    private readonly IAccessTokenRevocationCheck _revocation;
    private readonly IRefreshTokenRepository _refreshTokenRepository;
    private readonly IUserSessionRepository _sessionRepository;
    private readonly ICredentialHasher _credentialHasher;
    private readonly ILogger<IntrospectTokenQueryHandler> _logger;

    public IntrospectTokenQueryHandler(
        IApplicationAccessTokenValidator applicationTokens,
        IApplicationRepository applicationRepository,
        IAccessTokenRevocationCheck revocation,
        IRefreshTokenRepository refreshTokenRepository,
        IUserSessionRepository sessionRepository,
        ICredentialHasher credentialHasher,
        ILogger<IntrospectTokenQueryHandler> logger)
    {
        _applicationTokens = applicationTokens;
        _applicationRepository = applicationRepository;
        _revocation = revocation;
        _refreshTokenRepository = refreshTokenRepository;
        _sessionRepository = sessionRepository;
        _credentialHasher = credentialHasher;
        _logger = logger;
    }

    private static IntrospectTokenResponse Inactive => new() { Active = false };

    /// <summary>
    /// The value type the token validator gives a claim whose payload value is a JSON object:
    /// <c>Microsoft.IdentityModel.JsonWebTokens.JsonClaimValueTypes.Json</c>, a package this
    /// project does not reference.
    /// </summary>
    private const string JsonClaimValueType = "JSON";

    public async Task<ErrorOr<IntrospectTokenResponse>> Handle(
        IntrospectTokenQuery request,
        CancellationToken cancellationToken)
    {
        var caller = await request.Caller.ResolveAsync(
            _applicationRepository, MachineClients.Scopes.TokensIntrospect, cancellationToken);
        if (caller.IsError)
        {
            return caller.Errors;
        }

        if (string.IsNullOrWhiteSpace(request.Token))
        {
            return Inactive;
        }

        var tokenType = request.TokenTypeHint;

        // Try to determine token type if not hinted
        if (tokenType == null)
        {
            // JWT tokens contain dots
            tokenType = request.Token.Contains('.')
                ? TokenTypeHint.AccessToken
                : TokenTypeHint.RefreshToken;
        }

        if (tokenType == TokenTypeHint.AccessToken)
        {
            return await IntrospectAccessTokenAsync(caller.Value, request.Token);
        }
        else
        {
            return await IntrospectRefreshTokenAsync(caller.Value, request.Token, cancellationToken);
        }
    }

    private async Task<ErrorOr<IntrospectTokenResponse>> IntrospectAccessTokenAsync(AppEntity caller, string token)
    {
        var validationResult = await _applicationTokens.ValidateAsync(token);
        if (validationResult.IsError)
        {
            _logger.LogDebug("Token introspection - not an application access token");
            return Inactive;
        }

        var claims = validationResult.Value;

        // The validation allows exactly one audience: issued to the caller, or not its business.
        // Codes are compared as the server compares them, in upper case (Application.Code).
        var audience = GetClaimValue(claims, JwtClaimNames.Audience);
        if (audience is null
            || !string.Equals(audience.ToUpperInvariant(), caller.Code.ToUpperInvariant(), StringComparison.Ordinal))
        {
            _logger.LogDebug("Token introspection - application {ApplicationId} asked about another audience's token", caller.Id);
            return Inactive;
        }

        // The token's jti, its session (a sign-out, a session ended from the list, a single
        // logout) and the person's sign-out of everything: this platform's own API refuses the
        // token from that moment, and the application must hear the same, not wait for it to
        // expire. The token-exchange grant asks the same check.
        var jti = GetClaimValue(claims, JwtClaimNames.JwtId);
        var sid = GetClaimValue(claims, JwtClaimNames.Sid);
        var subClaim = GetClaimValue(claims, JwtClaimNames.Subject);
        switch (_revocation.Check(claims))
        {
            case AccessTokenRevocation.Token:
                _logger.LogDebug("Token introspection - token is blacklisted: {Jti}", jti);
                return Inactive;
            case AccessTokenRevocation.Session:
                _logger.LogDebug("Token introspection - session is revoked: {SessionId}", sid);
                return Inactive;
            case AccessTokenRevocation.User:
                _logger.LogDebug("Token introspection - user tokens are revoked for user: {UserId}", subClaim);
                return Inactive;
        }

        return new IntrospectTokenResponse
        {
            Active = true,
            TokenType = "bearer",
            Scope = GetClaimValue(claims, JwtClaimNames.Scope),
            ClientId = audience,
            Sub = subClaim,
            Jti = jti,
            Iss = GetClaimValue(claims, JwtClaimNames.Issuer),
            Aud = audience,
            Email = GetClaimValue(claims, JwtClaimNames.Email),
            Username = GetClaimValue(claims, JwtClaimNames.Email),
            Exp = GetLongClaimValue(claims, JwtClaimNames.Expiration),
            Iat = GetLongClaimValue(claims, JwtClaimNames.IssuedAt),
            Nbf = GetLongClaimValue(claims, "nbf"),
            Roles = claims.FindAll(JwtClaimNames.Roles).Select(c => c.Value).ToList(),
            Permissions = claims.FindAll(JwtClaimNames.Permissions).Select(c => c.Value).ToList(),
            Act = GetActor(claims)
        };
    }

    /// <summary>
    /// The token's <c>act</c> claim (RFC 8693 §4.1), when it carries one: a JSON object whose
    /// <c>sub</c> names the acting party. Read from the JSON text the validator keeps for an
    /// object claim, and only for one (its value type); a string, even one holding JSON text, is
    /// left out, never guessed.
    /// </summary>
    private static IntrospectActor? GetActor(ClaimsPrincipal claims)
    {
        var claim = claims.FindFirst(JwtClaimNames.Act);
        if (claim is null || claim.ValueType != JsonClaimValueType)
        {
            return null;
        }

        var value = claim.Value;

        try
        {
            using var document = JsonDocument.Parse(value);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(JwtClaimNames.Subject, out var sub)
                && sub.ValueKind == JsonValueKind.String
                    ? new IntrospectActor { Sub = sub.GetString()! }
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<ErrorOr<IntrospectTokenResponse>> IntrospectRefreshTokenAsync(
        AppEntity caller,
        string token,
        CancellationToken cancellationToken)
    {
        // Look the token up by every fingerprint it may be stored under
        var candidates = _credentialHasher.Candidates(CredentialPurpose.RefreshToken, token);
        var refreshToken = await _refreshTokenRepository.GetByTokenHashAsync(candidates, cancellationToken);

        if (refreshToken == null)
        {
            _logger.LogDebug("Token introspection - refresh token not found");
            return Inactive;
        }

        // Issued to the caller, or not its business: a platform refresh token has no application.
        if (refreshToken.ApplicationId != caller.Id)
        {
            _logger.LogDebug("Token introspection - application {ApplicationId} asked about another client's refresh token", caller.Id);
            return Inactive;
        }

        // Check if active (not revoked and not expired)
        if (refreshToken.IsRevoked || refreshToken.IsExpired())
        {
            _logger.LogDebug("Token introspection - refresh token is not active");
            return Inactive;
        }

        // The refresh grant asks the token's session, and refuses a token that names none, or one
        // that ended or has no row. So does this.
        var session = refreshToken.SessionId is { } sessionId
            ? await _sessionRepository.GetByIdAsync(sessionId, cancellationToken)
            : null;
        if (session is not { IsActive: true })
        {
            _logger.LogDebug("Token introspection - the refresh token's session has ended");
            return Inactive;
        }

        return new IntrospectTokenResponse
        {
            Active = true,
            TokenType = "refresh_token",
            ClientId = caller.Code,
            Sub = refreshToken.UserId.ToString(),
            Exp = new DateTimeOffset(refreshToken.ExpiresAt).ToUnixTimeSeconds(),
            Iat = new DateTimeOffset(refreshToken.CreatedAt).ToUnixTimeSeconds()
        };
    }

    private static string? GetClaimValue(ClaimsPrincipal claims, string claimType)
    {
        return claims.FindFirst(claimType)?.Value;
    }

    private static long? GetLongClaimValue(ClaimsPrincipal claims, string claimType)
    {
        var value = claims.FindFirst(claimType)?.Value;
        if (!string.IsNullOrEmpty(value) && long.TryParse(value, out var result))
        {
            return result;
        }
        return null;
    }
}
