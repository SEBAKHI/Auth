using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using ErrorOr;

namespace Auth.Application.Common;

/// <summary>
/// Authority over the platform is given only by an administrator who has just proved who they are:
/// a session left open, or stolen, would otherwise be enough to make another account an
/// administrator and keep the platform after the session ends.
/// </summary>
/// <remarks>
/// Platform scope only, and only a grant that carries something: a role inside an application, and a
/// platform role without a permission, ask for nothing. The same reach as
/// <see cref="PlatformGrantFactorGuard"/>, which asks about the account that receives; this asks
/// about the one who gives. Asked after the rules that say whether they may give it at all, so
/// nobody proves themself only to be refused.
/// </remarks>
public class PlatformGrantProof
{
    private readonly IReauthenticationGuard _reauthenticationGuard;

    public PlatformGrantProof(IReauthenticationGuard reauthenticationGuard)
    {
        _reauthenticationGuard = reauthenticationGuard;
    }

    /// <summary>
    /// <c>Auth.ReauthenticationRequired</c> when the grant reaches the platform and the administrator's
    /// sign-in, or last proof, is too old. Changes nothing.
    /// </summary>
    /// <param name="actorId">The administrator.</param>
    /// <param name="actorSessionId">The session their token belongs to.</param>
    /// <param name="atPlatformScope">Whether the grant is made on the platform, outside any application.</param>
    /// <param name="grantedPermissions">What it hands over.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<ErrorOr<Success>> EnsureProvedAsync(
        Guid actorId,
        Guid? actorSessionId,
        bool atPlatformScope,
        IEnumerable<Permission> grantedPermissions,
        CancellationToken cancellationToken)
    {
        if (!atPlatformScope || !grantedPermissions.Any(permission => permission.IsActive))
        {
            return Result.Success;
        }

        var recent = await _reauthenticationGuard.EnsureRecentSignInAsync(actorId, actorSessionId, cancellationToken);
        return recent.IsError ? recent.Errors : Result.Success;
    }
}
