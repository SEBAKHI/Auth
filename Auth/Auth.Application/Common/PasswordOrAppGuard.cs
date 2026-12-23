using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;

namespace Auth.Application.Common;

/// <summary>
/// Authority over the platform is held only by an account that has a password or an authenticator
/// app: with neither, the mailbox alone would open it.
/// </summary>
/// <remarks>
/// <para>
/// The rule the password's removal already follows (<see cref="UserErrors.PasswordRemovalRequiresAuthenticatorApp"/>),
/// asked at the two other moments that could break it: when the authority is given, and when the
/// app goes. It never depends on <c>TwoFactor:EnforceForPlatformAdmins</c>, which asks for more than
/// this and is <see cref="PlatformGrantFactorGuard"/>'s.
/// </para>
/// <para>
/// Platform scope only, the scope the platform token reads, and only what carries an active
/// permission. The app is read from the account's factor row, never from the account's flag, which
/// the emailed code raises too. A passkey does not count: passkeys can be switched off in the
/// settings, and an account that leaned on one would then have nothing.
/// </para>
/// </remarks>
public class PasswordOrAppGuard
{
    private readonly ITwoFactorStateStore _twoFactorStateStore;
    private readonly IPermissionRepository _permissionRepository;
    private readonly ILogger<PasswordOrAppGuard> _logger;

    public PasswordOrAppGuard(
        ITwoFactorStateStore twoFactorStateStore,
        IPermissionRepository permissionRepository,
        ILogger<PasswordOrAppGuard> logger)
    {
        _twoFactorStateStore = twoFactorStateStore;
        _permissionRepository = permissionRepository;
        _logger = logger;
    }

    /// <summary>For a role or a permission given to one account.</summary>
    /// <param name="account">The account receiving it.</param>
    /// <param name="atPlatformScope">Whether the grant is made on the platform, outside any application.</param>
    /// <param name="grantedPermissions">What it hands over.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<ErrorOr<Success>> EnsureAccountMayReceiveAsync(
        User account,
        bool atPlatformScope,
        IEnumerable<Permission> grantedPermissions,
        CancellationToken cancellationToken)
    {
        if (!atPlatformScope
            || !grantedPermissions.Any(permission => permission.IsActive)
            || account.PasswordHash is not null
            || (await _twoFactorStateStore.GetQualifyingFactorsAsync(account.Id, cancellationToken)).Totp)
        {
            return Result.Success;
        }

        _logger.LogWarning(
            "Refused a platform grant to user {UserId}: the account has neither a password nor an authenticator app",
            account.Id);
        return UserErrors.PlatformAuthorityNeedsPasswordOrApp;
    }

    /// <summary>For a permission added to a role: every account holding the role receives it.</summary>
    public async Task<ErrorOr<Success>> EnsureRoleHoldersMayReceiveAsync(
        Role role,
        Permission permission,
        CancellationToken cancellationToken)
    {
        if (role.ApplicationId is not null
            || !permission.IsActive
            || !await _twoFactorStateStore.HasPlatformRoleHolderWithoutPasswordOrAppAsync(role.Id, cancellationToken))
        {
            return Result.Success;
        }

        _logger.LogWarning(
            "Refused adding {PermissionCode} to role {RoleId}: an account holding the role at platform scope has neither a password nor an authenticator app",
            permission.Code.Value, role.Id);
        return RoleErrors.HolderNeedsPasswordOrApp;
    }

    /// <summary>
    /// Whether the app has to stay on <paramref name="account"/>: it holds authority over the platform
    /// and has no password, so without the app the mailbox alone would open it.
    /// </summary>
    public async Task<bool> MustKeepAppAsync(User account, CancellationToken cancellationToken) =>
        account.PasswordHash is null
        && (await _permissionRepository.GetUserEffectivePermissionsAsync(account.Id, cancellationToken)).Count > 0;
}
