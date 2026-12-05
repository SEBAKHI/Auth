using System.Security.Claims;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;

namespace Auth.Application.Features.Authentication.Common;

/// <summary>
/// <see cref="IAccessTokenRevocationCheck"/> over the revocation store this platform's own API
/// reads (<see cref="ITokenBlacklistService"/>): the same three checks introspection made inline
/// before OI-293, in the same order.
/// </summary>
public sealed class AccessTokenRevocationCheck : IAccessTokenRevocationCheck
{
    private readonly ITokenBlacklistService _blacklist;

    public AccessTokenRevocationCheck(ITokenBlacklistService blacklist)
    {
        _blacklist = blacklist;
    }

    /// <inheritdoc />
    public AccessTokenRevocation Check(ClaimsPrincipal claims)
    {
        var jti = claims.FindFirst(JwtClaimNames.JwtId)?.Value;
        if (!string.IsNullOrEmpty(jti) && _blacklist.IsTokenBlacklisted(jti))
        {
            return AccessTokenRevocation.Token;
        }

        // A terminated session's access tokens (a sign-out, a session ended from the list, a
        // single logout) are refused by this platform's own API from that moment.
        var sid = claims.FindFirst(JwtClaimNames.Sid)?.Value;
        if (!string.IsNullOrEmpty(sid) && _blacklist.IsSessionBlacklisted(sid))
        {
            return AccessTokenRevocation.Session;
        }

        // The person's sign-out of everything reaches every token issued before it.
        if (Guid.TryParse(claims.FindFirst(JwtClaimNames.Subject)?.Value, out var userId)
            && long.TryParse(claims.FindFirst(JwtClaimNames.IssuedAt)?.Value, out var iatUnix)
            && _blacklist.AreUserTokensBlacklisted(userId, DateTimeOffset.FromUnixTimeSeconds(iatUnix).UtcDateTime))
        {
            return AccessTokenRevocation.User;
        }

        return AccessTokenRevocation.None;
    }
}
