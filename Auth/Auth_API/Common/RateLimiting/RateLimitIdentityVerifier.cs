using Auth.Shared.RateLimiting;
using Auth_API.Common.Authentication;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// Verifies the rate-limit identity cookie (OI-326 PR D) with the parameters
/// <see cref="AccessTokenValidation.IdentityCookie"/> builds, which <see cref="BearerSchemeRegistration"/>
/// hands it from the arguments it builds the schemes with: the person a request to one of
/// <see cref="RateLimitIdentity.Endpoints"/> counts on, or nobody.
/// </summary>
/// <remarks>
/// The handler is the one the schemes validate with, without claim mapping, so <c>sub</c> keeps its name.
/// It never refuses a request: a cookie that does not verify, or that cannot be read, names nobody, and
/// the request counts on its network as it did before PR D.
/// </remarks>
public sealed class RateLimitIdentityVerifier
{
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };

    public RateLimitIdentityVerifier(TokenValidationParameters parameters)
    {
        Parameters = parameters;
    }

    /// <summary>The parameters the cookie is verified with; a guard holds them equal to the gateway's.</summary>
    public TokenValidationParameters Parameters { get; }

    /// <summary>The <c>sub</c> of <paramref name="token"/> when it verifies and names someone; null otherwise.</summary>
    public async Task<string?> PersonAsync(string? token) => (await VerifyAsync(token))?.Person;

    /// <summary>
    /// The person <paramref name="token"/> names and when it ends, when it verifies and names someone; null otherwise.
    /// The end lets the account bar renew an identity ahead (owner's word on deviation row 484 (a)).
    /// </summary>
    public async Task<VerifiedRateLimitIdentity?> VerifyAsync(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        try
        {
            var result = await _handler.ValidateTokenAsync(token, Parameters);
            return result.IsValid && result.SecurityToken is JsonWebToken { Subject: { Length: > 0 } subject } verified
                ? new VerifiedRateLimitIdentity(subject, verified.ValidTo)
                : null;
        }
        catch (Exception)
        {
            // An identity is never a reason to refuse or fail a request: one that cannot be read names
            // nobody, as one that does not verify does.
            return null;
        }
    }
}

/// <summary>A rate-limit identity that verified: the person it names, and when it ends (its exp, UTC).</summary>
/// <param name="Person">The identity's <c>sub</c>.</param>
/// <param name="EndsAt">Its exp, as a UTC time.</param>
public sealed record VerifiedRateLimitIdentity(string Person, DateTime EndsAt);
