using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth_API.Modules.UserManagement.EventHandlers;

/// <summary>
/// Whoever is given a permission on the platform joins the team, however the account was made: a
/// colleague who signed up like anyone else would otherwise stay among the people who use the
/// applications once the permission is taken away.
/// </summary>
/// <remarks>
/// A role inside an application says nothing about the team. Neither does a platform role that
/// carries no permission, such as the seeded "user" role, so what decides is what the role brings,
/// not what the account already held. Taking the permission away moves nobody back: leaving the team
/// is an administrator's decision. A permission added to a role later moves none of its holders, since
/// such a role may be everybody's. What is stored here decides only while the account holds nothing on
/// the platform: whoever holds a permission there is shown with the team in any case (<see cref="Auth.Domain.Entities.User.ListedAs"/>),
/// so a failure here hides no administrator. Best-effort: the grant has committed.
/// </remarks>
public class PlatformAuthorityAccountTypeEventHandler
    : INotificationHandler<RoleAssignedEvent>, INotificationHandler<UserPermissionGrantedEvent>
{
    private readonly IUserRepository _userRepository;
    private readonly IPermissionRepository _permissionRepository;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly ILogger<PlatformAuthorityAccountTypeEventHandler> _logger;

    public PlatformAuthorityAccountTypeEventHandler(
        IUserRepository userRepository,
        IPermissionRepository permissionRepository,
        IDomainEventDispatcher eventDispatcher,
        ILogger<PlatformAuthorityAccountTypeEventHandler> logger)
    {
        _userRepository = userRepository;
        _permissionRepository = permissionRepository;
        _eventDispatcher = eventDispatcher;
        _logger = logger;
    }

    public Task Handle(RoleAssignedEvent notification, CancellationToken cancellationToken) =>
        JoinTheTeamAsync(
            notification.UserId, notification.ApplicationId, notification.RoleId, notification.AssignedBy, cancellationToken);

    public Task Handle(UserPermissionGrantedEvent notification, CancellationToken cancellationToken) =>
        JoinTheTeamAsync(
            notification.UserId, notification.ApplicationId, throughRoleId: null, notification.GrantedBy, cancellationToken);

    private async Task JoinTheTeamAsync(
        Guid userId, Guid? applicationId, Guid? throughRoleId, Guid grantedBy, CancellationToken cancellationToken)
    {
        if (applicationId is not null)
        {
            return;
        }

        try
        {
            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null || user.AccountType == AccountType.Team)
            {
                return;
            }

            if (throughRoleId is { } roleId
                && (await _permissionRepository.GetRolePermissionsAsync(roleId, cancellationToken)).Count == 0)
            {
                return;
            }

            if (user.ChangeAccountType(AccountType.Team, grantedBy)
                && await _userRepository.SetAccountTypeAsync(userId, AccountType.Team, grantedBy, cancellationToken))
            {
                await _eventDispatcher.DispatchEventsAsync(user, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "User {UserId} was given a permission on the platform but could not be moved to the team", userId);
        }
    }
}
