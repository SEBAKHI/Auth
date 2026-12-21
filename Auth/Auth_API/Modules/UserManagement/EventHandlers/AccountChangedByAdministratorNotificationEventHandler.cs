using System.Globalization;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth_API.Modules.UserManagement.EventHandlers;

/// <summary>
/// Tells a person what an administrator just did to their account (owner decision, 2026-12-21): a
/// lock and its end, a deactivation and its end, a deletion, a change of their details or picture,
/// a role or a permission given or taken.
/// </summary>
/// <remarks>
/// <para>
/// Three people are not told. Whoever did it to their own account knows. Nobody did what the
/// platform did by itself, such as an application's default role. And an address nobody has
/// confirmed may be a stranger's, so nothing about an account goes to it: an account an
/// administrator has just created is confirmed by its first sign-in.
/// </para>
/// <para>
/// The notice says "an administrator", never which one, and never the reason of a lock: both are in
/// the audit log, for colleagues. It links to nothing but the person's own page, and to nothing at
/// all when they cannot sign in.
/// </para>
/// <para>
/// One handler for every such event, because it does one thing. Best-effort: the change has
/// committed, so a failure is logged and never reaches the publisher, which runs an event's handlers
/// one after another. The email itself is at-least-once, through the notification outbox.
/// </para>
/// </remarks>
public class AccountChangedByAdministratorNotificationEventHandler :
    INotificationHandler<UserLockedEvent>,
    INotificationHandler<UserUnlockedEvent>,
    INotificationHandler<UserDeactivatedEvent>,
    INotificationHandler<UserActivatedEvent>,
    INotificationHandler<UserDeletedEvent>,
    INotificationHandler<UserProfileUpdatedEvent>,
    INotificationHandler<UserProfileImageChangedEvent>,
    INotificationHandler<RoleAssignedEvent>,
    INotificationHandler<UserRoleRemovedEvent>,
    INotificationHandler<UserPermissionGrantedEvent>,
    INotificationHandler<UserPermissionRevokedEvent>
{
    /// <summary>
    /// Exactly the variables the <c>account-changed-by-admin</c> type catalogues (seed 10), and that
    /// its seven templates may name (<c>AccountChangedByAdminSeedContractTests</c>).
    /// </summary>
    public static readonly IReadOnlyList<string> Variables =
    [
        "UserName",
        "ChangeKind",
        "OccurredAtUtc",
        "LockedUntilUtc",
        "NameChanged",
        "PhoneChanged",
        "LanguageChanged",
        "TimeZoneChanged",
        "PictureChanged",
        "RoleName",
        "PermissionName",
        "ApplicationName",
        "AccountLink",
    ];

    /// <summary>After one of these the person cannot sign in, so there is no page of theirs to open.</summary>
    private static readonly HashSet<string> ShutsTheAccount = new(StringComparer.Ordinal)
    {
        AccountChangeKinds.Locked, AccountChangeKinds.Deactivated, AccountChangeKinds.Deleted,
    };

    private readonly IUserRepository _userRepository;
    private readonly IPermissionRepository _permissionRepository;
    private readonly IApplicationRepository _applicationRepository;
    private readonly INotificationService _notificationService;
    private readonly EmailSettings _emailSettings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AccountChangedByAdministratorNotificationEventHandler> _logger;

    public AccountChangedByAdministratorNotificationEventHandler(
        IUserRepository userRepository,
        IPermissionRepository permissionRepository,
        IApplicationRepository applicationRepository,
        INotificationService notificationService,
        IOptionsSnapshot<EmailSettings> emailSettings,
        TimeProvider timeProvider,
        ILogger<AccountChangedByAdministratorNotificationEventHandler> logger)
    {
        _userRepository = userRepository;
        _permissionRepository = permissionRepository;
        _applicationRepository = applicationRepository;
        _notificationService = notificationService;
        _emailSettings = emailSettings.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public Task Handle(UserLockedEvent notification, CancellationToken cancellationToken) =>
        TellAsync(notification.UserId, notification.LockedBy, AccountChangeKinds.Locked, cancellationToken,
            variables => variables["LockedUntilUtc"] =
                notification.LockoutEnd?.ToString("u", CultureInfo.InvariantCulture));

    public Task Handle(UserUnlockedEvent notification, CancellationToken cancellationToken) =>
        TellAsync(notification.UserId, notification.UnlockedBy, AccountChangeKinds.Unlocked, cancellationToken);

    public Task Handle(UserDeactivatedEvent notification, CancellationToken cancellationToken) =>
        TellAsync(notification.UserId, notification.DeactivatedBy, AccountChangeKinds.Deactivated, cancellationToken);

    public Task Handle(UserActivatedEvent notification, CancellationToken cancellationToken) =>
        TellAsync(notification.UserId, notification.ActivatedBy, AccountChangeKinds.Activated, cancellationToken);

    public Task Handle(UserDeletedEvent notification, CancellationToken cancellationToken) =>
        TellAsync(notification.UserId, notification.DeletedBy, AccountChangeKinds.Deleted, cancellationToken);

    // Which details, never their values: the person sees those on their own page. A change of
    // nothing but the console's colours is not worth a message.
    public Task Handle(UserProfileUpdatedEvent notification, CancellationToken cancellationToken)
    {
        bool Changed(params string[] fields) => notification.Changes.Any(change => fields.Contains(change.Field));

        return notification.Changes.All(change => change.Field == ProfileFields.Theme)
            ? Task.CompletedTask
            : TellAsync(notification.UserId, notification.UpdatedBy, AccountChangeKinds.Updated, cancellationToken,
                variables =>
                {
                    variables["NameChanged"] = Changed(ProfileFields.FirstName, ProfileFields.LastName);
                    variables["PhoneChanged"] = Changed(ProfileFields.PhoneNumber);
                    variables["LanguageChanged"] = Changed(ProfileFields.PreferredLanguage);
                    variables["TimeZoneChanged"] = Changed(ProfileFields.TimeZone);
                });
    }

    public Task Handle(UserProfileImageChangedEvent notification, CancellationToken cancellationToken) =>
        TellAsync(notification.UserId, notification.ChangedBy, AccountChangeKinds.Updated, cancellationToken,
            variables => variables["PictureChanged"] = true);

    public Task Handle(RoleAssignedEvent notification, CancellationToken cancellationToken) =>
        TellAsync(notification.UserId, notification.AssignedBy, AccountChangeKinds.RoleGiven, cancellationToken,
            variables => variables["RoleName"] = notification.RoleName, notification.ApplicationId);

    public Task Handle(UserRoleRemovedEvent notification, CancellationToken cancellationToken) =>
        TellAsync(notification.UserId, notification.RemovedBy, AccountChangeKinds.RoleRemoved, cancellationToken,
            variables => variables["RoleName"] = notification.RoleName, notification.ApplicationId);

    public Task Handle(UserPermissionGrantedEvent notification, CancellationToken cancellationToken) =>
        TellAsync(notification.UserId, notification.GrantedBy, AccountChangeKinds.PermissionGiven, cancellationToken,
            applicationId: notification.ApplicationId, permission: (notification.PermissionId, notification.PermissionCode));

    public Task Handle(UserPermissionRevokedEvent notification, CancellationToken cancellationToken) =>
        TellAsync(notification.UserId, notification.RevokedBy, AccountChangeKinds.PermissionRemoved, cancellationToken,
            applicationId: notification.ApplicationId, permission: (notification.PermissionId, notification.PermissionCode));

    private async Task TellAsync(
        Guid userId,
        Guid changedBy,
        string changeKind,
        CancellationToken cancellationToken,
        Action<Dictionary<string, object?>>? describe = null,
        Guid? applicationId = null,
        (Guid Id, string Code)? permission = null)
    {
        if (changedBy == userId || changedBy == Guid.Empty || changedBy == WellKnownUserIds.System)
        {
            return;
        }

        try
        {
            // Deleted ones included: that one is told too, in its own language.
            var user = await _userRepository.GetByIdIncludeDeletedAsync(userId, cancellationToken);
            if (user is null || !user.EmailConfirmed)
            {
                return;
            }

            // Every variable, whatever happened: the templates test each of them.
            var variables = Variables.ToDictionary(name => name, _ => (object?)null, StringComparer.Ordinal);
            variables["UserName"] = user.NameToShow;
            variables["ChangeKind"] = changeKind;
            variables["OccurredAtUtc"] = _timeProvider.GetUtcNow().UtcDateTime.ToString("u", CultureInfo.InvariantCulture);
            foreach (var flag in Variables.Where(name => name.EndsWith("Changed", StringComparison.Ordinal)))
            {
                variables[flag] = false;
            }

            describe?.Invoke(variables);
            if (permission is { } held)
            {
                variables["PermissionName"] =
                    (await _permissionRepository.GetByIdAsync(held.Id, cancellationToken))?.Name ?? held.Code;
            }

            if (applicationId is { } id)
            {
                variables["ApplicationName"] = (await _applicationRepository.GetByIdAsync(id, cancellationToken))?.Name;
            }

            if (!ShutsTheAccount.Contains(changeKind))
            {
                variables["AccountLink"] = _emailSettings.BuildFrontendUrl("/profile");
            }

            var sent = await _notificationService.SendAsync(
                new NotificationRequest
                {
                    TypeCode = NotificationTypeCodes.AccountChangedByAdmin,
                    RecipientAddress = user.Email.Value,
                    RecipientName = user.NameToShow,
                    RecipientUserId = user.Id,
                    LanguageCode = user.PreferredLanguage,
                    TriggeredBy = changedBy,
                    Variables = variables
                },
                cancellationToken);

            if (sent.IsError)
            {
                _logger.LogError(
                    "Failed to tell user {UserId} what an administrator did to the account ({ChangeKind}): {Error}",
                    userId, changeKind, sent.FirstError.Description);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Failed to tell user {UserId} what an administrator did to the account ({ChangeKind})", userId, changeKind);
        }
    }
}
