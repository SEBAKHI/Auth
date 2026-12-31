namespace Auth.Domain.Constants;

/// <summary>
/// The category an audit row is filed under. Nine of them, and the list is
/// closed: <see cref="AuditActions.ByCode"/> assigns every action to exactly one.
/// </summary>
/// <remarks>
/// These strings reach <c>dbo.AuditLogs.ActionType</c> unchanged. Renaming one
/// orphans every row already written under the old name, so a change here is a
/// data migration, not a rename.
/// </remarks>
public static class AuditActionTypes
{
    /// <summary>Signing in and signing out.</summary>
    public const string Authentication = "Authentication";

    /// <summary>Who may do what: roles, permissions, and their grants.</summary>
    public const string Authorization = "Authorization";

    /// <summary>Credentials, second factors, lockouts, keys, sessions.</summary>
    public const string Security = "Security";

    /// <summary>The lifecycle of an account, up to and including its destruction.</summary>
    public const string UserManagement = "UserManagement";

    /// <summary>Operator changes to the platform itself.</summary>
    public const string Administration = "Administration";

    /// <summary>Registered client applications and access to them.</summary>
    public const string Application = "Application";

    /// <summary>Organizations and who owns them.</summary>
    public const string OrganizationManagement = "OrganizationManagement";

    /// <summary>Issuing and revoking API keys.</summary>
    public const string ApiKeyManagement = "ApiKeyManagement";

    /// <summary>Actions with no human actor: workers, sweeps, publications.</summary>
    public const string System = "System";

    /// <summary>Every category, in the order the console presents them.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        Authentication,
        Authorization,
        Security,
        UserManagement,
        Administration,
        Application,
        OrganizationManagement,
        ApiKeyManagement,
        System
    ];
}

/// <summary>
/// Every action this system records, and the category each is filed under.
/// The single source of truth for both halves of an audit row.
/// </summary>
/// <remarks>
/// <para>
/// Before this class the two values were string literals repeated across
/// forty-nine call sites. Nothing held them together: an action could be filed
/// under one category in the handler that wrote it and another in the handler
/// beside it, and no compiler or test would say so.
/// </para>
/// <para>
/// Worse for anyone taking an inventory, four of the codes are produced by a
/// conditional rather than a literal (<c>application.activated</c> /
/// <c>application.deactivated</c> and <c>user.logout</c> /
/// <c>user.logout.all</c>), so a list built by searching for quoted strings
/// silently misses them. The first inventory written for this change did exactly
/// that and came back four short, sign-out among them.
/// </para>
/// <para>
/// The codes themselves are unchanged from what the handlers already wrote, to
/// the character. Production rows and new rows have to stay filterable by the
/// same value, so this class names existing strings rather than choosing better
/// ones. <c>AuditCatalogCoverageTests</c> holds the call sites and this
/// catalogue together in both directions.
/// </para>
/// </remarks>
public static class AuditActions
{
    // Authentication
    public const string UserLogin = "user.login";

    /// <summary>Signed out of one device.</summary>
    public const string UserLogout = "user.logout";

    /// <summary>
    /// Signed out everywhere. A separate code from <see cref="UserLogout"/>
    /// because the two answer different questions while reading an incident.
    /// </summary>
    public const string UserLogoutAll = "user.logout.all";

    /// <summary>
    /// A self-registration was started for an address. Under verify-first
    /// registration no account exists until the code comes back, so an
    /// abandoned or abusive attempt would otherwise leave no row at all — and
    /// those are the attempts worth monitoring. Filed under Authentication,
    /// beside sign-in: it is a stranger presenting an address, not user
    /// management, and the subject is a pending row rather than a user.
    /// </summary>
    public const string RegistrationStarted = "registration.started";

    /// <summary>
    /// An application's server acted for a signed-in person in another application (OI-293,
    /// OAuth token exchange): the first token of each of the person's sessions in the acting
    /// application and each target, not every token. Filed under Authentication, beside sign-in:
    /// it is the person's authority reaching an application they did not sign in to themselves.
    /// </summary>
    public const string TokenExchanged = "token.exchanged";

    /// <summary>
    /// A person agreed, on the consent page, that an application which acts for its users in other
    /// applications may act for them (OI-293 P5), for the program address they signed in through.
    /// Filed under Authentication, beside <see cref="TokenExchanged"/>, which it allows.
    /// </summary>
    public const string DelegationConsentGranted = "delegation.consent.granted";

    // Authorization
    public const string PermissionGranted = "permission.granted";
    public const string PermissionRevoked = "permission.revoked";
    public const string RoleAssigned = "role.assigned";
    public const string RoleRemoved = "role.removed";
    public const string RoleCreated = "role.created";
    public const string RoleUpdated = "role.updated";
    public const string RoleDeleted = "role.deleted";
    public const string RolePermissionGranted = "role.permission.granted";
    public const string RolePermissionRevoked = "role.permission.revoked";

    /// <summary>
    /// An application role given to, or taken from, a member within an organization
    /// (OrganizationUserRoles). Filed under Authorization beside role.assigned: it
    /// changes what the member's tokens for that application carry.
    /// </summary>
    public const string OrganizationAppRoleAssigned = "organization.app_role_assigned";
    public const string OrganizationAppRoleRemoved = "organization.app_role_removed";

    /// <summary>
    /// A member removed from an organization, with the application roles and permissions
    /// the removal deleted. Filed under Authorization: it changes what the person's tokens
    /// for the organization's applications carry.
    /// </summary>
    public const string OrganizationMemberRemoved = "organization.member_removed";
    /// <summary>A member's membership role changed. Filed under Authorization beside its removal.</summary>
    public const string OrganizationMemberRoleChanged = "organization.member_role_changed";
    /// <summary>A member was given an application's permission directly, outside any role.</summary>
    public const string OrganizationMemberPermissionGranted = "organization.member_permission_granted";

    // Security
    public const string PasswordCreated = "password.created";
    public const string PasswordChanged = "password.changed";

    /// <summary>
    /// The account's password was removed by its owner (OI-215). The reason is in the details; rows
    /// from before 2026-12-21 may carry a second one, set-before-address-proven.
    /// </summary>
    public const string PasswordRemoved = "password.removed";

    /// <summary>
    /// A password reset link was sent to an account's address at a signed-in person's request
    /// (S13): an administrator's "send reset link", or the holder setting a password for their
    /// own account. The subject is the account; the performer is who asked.
    /// </summary>
    public const string PasswordResetLinkIssued = "password.reset_link_issued";
    public const string TwoFactorEnabled = "twofactor.enabled";
    public const string TwoFactorDisabled = "twofactor.disabled";
    public const string TwoFactorRecoveryCodesRegenerated = "twofactor.recovery-codes-regenerated";
    public const string TwoFactorAuthenticatorReplaced = "twofactor.authenticator-replaced";

    /// <summary>An administrator removed another account's second factor:
    /// <c>UserId</c> is that account, <c>PerformedBy</c> the administrator.</summary>
    public const string TwoFactorResetByAdministrator = "twofactor.reset-by-administrator";

    /// <summary>A signed-in session proved the second factor (a step-up).</summary>
    public const string TwoFactorSteppedUp = "twofactor.stepped-up";

    /// <summary>A signed-in person proved themself again inside a session, with no new sign-in;
    /// the row's details say what the proof proved.</summary>
    public const string SessionReauthenticated = "session.reauthenticated";

    /// <summary>The emailed code became the account's second factor (S24); the row's
    /// details say whether it took the place of an authenticator app.</summary>
    public const string TwoFactorEmailCodeEnabled = "twofactor.email-code-enabled";

    /// <summary>The emailed code stopped being the account's second factor (S24); the
    /// row's details say why: switched off, or replaced by an authenticator app.</summary>
    public const string TwoFactorEmailCodeDisabled = "twofactor.email-code-disabled";

    /// <summary>A passkey was added to the account (S20); the details name it.</summary>
    public const string PasskeyRegistered = "passkey.registered";

    /// <summary>
    /// A passkey stopped working (S20); the details say why (a value of
    /// <see cref="PasskeyRemovalReasons"/>). <c>PerformedBy</c> is the person who removed it,
    /// absent when a script did.
    /// </summary>
    public const string PasskeyRemoved = "passkey.removed";
    public const string UserLocked = "user.locked";
    public const string UserUnlocked = "user.unlocked";

    /// <summary>Wrong guesses reached the consecutive-failure limit: the account is
    /// locked with no expiry. <c>UserId</c> is the account; there is no actor.</summary>
    public const string UserHardLocked = "user.hard-locked";

    /// <summary>A platform sign-in was unusual while <c>Risk:Mode</c> was <c>Notify</c>
    /// (S25). <c>UserId</c> is the account and <c>PerformedBy</c> the account the sign-in
    /// proved; the details hold the signals and whether the hour floor held the email,
    /// never a place, an address or a device.</summary>
    public const string UserSignInUnusual = "user.sign-in-unusual";
    public const string ExternalLoginLinked = "external-login.linked";
    public const string SessionEnded = "session.ended";
    public const string WebhookKeyCreated = "webhookkey.created";
    public const string WebhookKeyRevoked = "webhookkey.revoked";

    // UserManagement
    public const string UserCreated = "user.created";

    /// <summary>An account moved between the team and the people who use the applications.</summary>
    public const string UserAccountTypeChanged = "user.account-type-changed";
    /// <summary>An administrator changed an account's details; the row holds each value before and after.</summary>
    public const string UserUpdated = "user.updated";
    /// <summary>An administrator set or removed the picture of somebody else's account.</summary>
    public const string UserProfileImageChanged = "user.profile-image-changed";
    /// <summary>An administrator brought an account back to active.</summary>
    public const string UserActivated = "user.activated";
    /// <summary>An administrator made an account inactive.</summary>
    public const string UserDeactivated = "user.deactivated";
    /// <summary>An administrator had the welcome message sent to an account they added without a password.</summary>
    public const string UserWelcomeSent = "user.welcome-sent";
    public const string UserDeleted = "user.deleted";

    /// <summary>An administrator destroyed the account outright rather than
    /// soft-deleting it.</summary>
    public const string UserHardDeleted = "user.harddeleted";
    public const string UserDeletionRequested = "user.deletion_requested";
    public const string UserDeletionCancelled = "user.deletion_cancelled";
    public const string UserDeletionCompleted = "user.deletion_completed";

    /// <summary>A deletion whose execution failed and was handed back to the
    /// worker for another attempt.</summary>
    public const string UserDeletionReapplied = "user.deletion_reapplied";

    // Administration
    public const string SystemSettingsUpdated = "system-settings.updated";
    public const string PlatformSettingsUpdated = "platform-settings.updated";
    public const string NotificationTemplatePublished = "notification-template.published";
    public const string NotificationTemplateUnpublished = "notification-template.unpublished";
    public const string NotificationTemplateRolledBack = "notification-template.rolled-back";
    public const string NotificationTemplateTestSent = "notification-template.test-sent";
    public const string NotificationTemplateDeleted = "notification-template.deleted";
    public const string NotificationLayoutPublished = "notification-layout.published";
    public const string NotificationLayoutDeleted = "notification-layout.deleted";
    public const string PrivacyPolicyVersionDeleted = "privacy-policy-version.deleted";
    public const string LoginDesignCreated = "login-design.created";
    public const string LoginDesignUpdated = "login-design.updated";
    public const string LoginDesignActivated = "login-design.activated";
    public const string LoginDesignDeactivated = "login-design.deactivated";
    public const string LoginDesignDeleted = "login-design.deleted";
    public const string SecretsValueChanged = "secrets.value.changed";
    public const string SecretsOperationConfirmationRequested = "secrets.operation.confirmation-requested";
    public const string SecretsOperationExecuted = "secrets.operation.executed";

    // Application
    public const string ApplicationAccessGranted = "application.access.granted";
    public const string ApplicationAccessRevoked = "application.access.revoked";
    public const string ApplicationActivated = "application.activated";
    public const string ApplicationDeactivated = "application.deactivated";
    public const string ApplicationRedirectUrisChanged = "application.redirect_uris.changed";
    public const string ApplicationLaunchAddressesChanged = "application.launch_addresses.changed";
    public const string ApplicationAppearanceChanged = "application.appearance.changed";
    public const string ApplicationLogoHeightChanged = "application.logo_height.changed";
    public const string ApplicationLoginPanelChanged = "application.login_panel.changed";
    public const string ApplicationTwoFactorRequirementChanged = "application.two-factor-requirement-changed";
    public const string ApplicationDelegationOpened = "application.delegation.opened";
    public const string ApplicationDelegationClosed = "application.delegation.closed";
    public const string ApplicationDelegationRequestLimitChanged = "application.delegation.request_limit.changed";
    public const string ApplicationDefaultMemberRoleChanged = "application.default_member_role.changed";
    public const string ApplicationAccessModeChanged = "application.access_mode.changed";

    // OrganizationManagement
    public const string OrganizationOwnershipTransferInitiated = "organization.ownership_transfer_initiated";
    public const string OrganizationOwnershipTransferred = "organization.ownership_transferred";
    public const string OrganizationProvisionedForApplication = "organization.provisioned_for_application";
    /// <summary>An organization was deleted, with every membership in it.</summary>
    public const string OrganizationDeleted = "organization.deleted";

    // ApiKeyManagement
    public const string ApiKeyCreated = "apikey.created";
    public const string ApiKeyRevoked = "apikey.revoked";
    public const string ApiKeyRotated = "apikey.rotated";
    public const string MachineKeyCreated = "machinekey.created";
    public const string MachineKeyRevoked = "machinekey.revoked";
    public const string MachineOrganizationsReadAllowed = "machineaccess.organizations_read_all.allowed";
    public const string MachineOrganizationsReadWithdrawn = "machineaccess.organizations_read_all.withdrawn";

    // System
    public const string SystemPrivacyPolicyContentSaved = "system.privacy_policy_content_saved";
    public const string SystemPrivacyPolicyPublished = "system.privacy_policy_published";
    public const string SystemPolicyNotificationSent = "system.policy_notification_sent";
    public const string SystemRetentionSweep = "system.retention_sweep";

    /// <summary>
    /// Every action, mapped to the single category it is filed under.
    /// </summary>
    /// <remarks>
    /// Ordinal comparison, not case-insensitive: these codes are written by this
    /// process alone and are always lower case. Accepting a differently-cased
    /// spelling would let two spellings of one action both look valid here while
    /// the database treats them as two rows and the console as two actions.
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, string> ByCode =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UserLogin] = AuditActionTypes.Authentication,
            [UserLogout] = AuditActionTypes.Authentication,
            [UserLogoutAll] = AuditActionTypes.Authentication,
            [RegistrationStarted] = AuditActionTypes.Authentication,
            [TokenExchanged] = AuditActionTypes.Authentication,
            [DelegationConsentGranted] = AuditActionTypes.Authentication,

            [PermissionGranted] = AuditActionTypes.Authorization,
            [PermissionRevoked] = AuditActionTypes.Authorization,
            [RoleAssigned] = AuditActionTypes.Authorization,
            [RoleRemoved] = AuditActionTypes.Authorization,
            [RoleCreated] = AuditActionTypes.Authorization,
            [RoleUpdated] = AuditActionTypes.Authorization,
            [RoleDeleted] = AuditActionTypes.Authorization,
            [RolePermissionGranted] = AuditActionTypes.Authorization,
            [RolePermissionRevoked] = AuditActionTypes.Authorization,
            [OrganizationAppRoleAssigned] = AuditActionTypes.Authorization,
            [OrganizationAppRoleRemoved] = AuditActionTypes.Authorization,
            [OrganizationMemberRemoved] = AuditActionTypes.Authorization,
            [OrganizationMemberRoleChanged] = AuditActionTypes.Authorization,
            [OrganizationMemberPermissionGranted] = AuditActionTypes.Authorization,

            [PasswordCreated] = AuditActionTypes.Security,
            [PasswordChanged] = AuditActionTypes.Security,
            [PasswordRemoved] = AuditActionTypes.Security,
            [PasswordResetLinkIssued] = AuditActionTypes.Security,
            [TwoFactorEnabled] = AuditActionTypes.Security,
            [TwoFactorDisabled] = AuditActionTypes.Security,
            [TwoFactorRecoveryCodesRegenerated] = AuditActionTypes.Security,
            [TwoFactorAuthenticatorReplaced] = AuditActionTypes.Security,
            [TwoFactorResetByAdministrator] = AuditActionTypes.Security,
            [TwoFactorSteppedUp] = AuditActionTypes.Security,
            [SessionReauthenticated] = AuditActionTypes.Security,
            [TwoFactorEmailCodeEnabled] = AuditActionTypes.Security,
            [TwoFactorEmailCodeDisabled] = AuditActionTypes.Security,
            [PasskeyRegistered] = AuditActionTypes.Security,
            [PasskeyRemoved] = AuditActionTypes.Security,
            [UserLocked] = AuditActionTypes.Security,
            [UserUnlocked] = AuditActionTypes.Security,
            [UserHardLocked] = AuditActionTypes.Security,
            [UserSignInUnusual] = AuditActionTypes.Security,
            [ExternalLoginLinked] = AuditActionTypes.Security,
            [SessionEnded] = AuditActionTypes.Security,
            [WebhookKeyCreated] = AuditActionTypes.Security,
            [WebhookKeyRevoked] = AuditActionTypes.Security,

            [UserCreated] = AuditActionTypes.UserManagement,
            [UserAccountTypeChanged] = AuditActionTypes.UserManagement,
            [UserUpdated] = AuditActionTypes.UserManagement,
            [UserProfileImageChanged] = AuditActionTypes.UserManagement,
            [UserActivated] = AuditActionTypes.UserManagement,
            [UserDeactivated] = AuditActionTypes.UserManagement,
            [UserWelcomeSent] = AuditActionTypes.UserManagement,
            [UserDeleted] = AuditActionTypes.UserManagement,
            [UserHardDeleted] = AuditActionTypes.UserManagement,
            [UserDeletionRequested] = AuditActionTypes.UserManagement,
            [UserDeletionCancelled] = AuditActionTypes.UserManagement,
            [UserDeletionCompleted] = AuditActionTypes.UserManagement,
            [UserDeletionReapplied] = AuditActionTypes.UserManagement,

            [SystemSettingsUpdated] = AuditActionTypes.Administration,
            [PlatformSettingsUpdated] = AuditActionTypes.Administration,
            [NotificationTemplatePublished] = AuditActionTypes.Administration,
            [NotificationTemplateUnpublished] = AuditActionTypes.Administration,
            [NotificationTemplateRolledBack] = AuditActionTypes.Administration,
            [NotificationTemplateTestSent] = AuditActionTypes.Administration,
            [NotificationTemplateDeleted] = AuditActionTypes.Administration,
            [NotificationLayoutPublished] = AuditActionTypes.Administration,
            [NotificationLayoutDeleted] = AuditActionTypes.Administration,
            [PrivacyPolicyVersionDeleted] = AuditActionTypes.Administration,
            [LoginDesignCreated] = AuditActionTypes.Administration,
            [LoginDesignUpdated] = AuditActionTypes.Administration,
            [LoginDesignActivated] = AuditActionTypes.Administration,
            [LoginDesignDeactivated] = AuditActionTypes.Administration,
            [LoginDesignDeleted] = AuditActionTypes.Administration,
            [SecretsValueChanged] = AuditActionTypes.Administration,
            [SecretsOperationConfirmationRequested] = AuditActionTypes.Administration,
            [SecretsOperationExecuted] = AuditActionTypes.Administration,

            [ApplicationAccessGranted] = AuditActionTypes.Application,
            [ApplicationAccessRevoked] = AuditActionTypes.Application,
            [ApplicationActivated] = AuditActionTypes.Application,
            [ApplicationDeactivated] = AuditActionTypes.Application,
            [ApplicationRedirectUrisChanged] = AuditActionTypes.Application,
            [ApplicationLaunchAddressesChanged] = AuditActionTypes.Application,
            [ApplicationAppearanceChanged] = AuditActionTypes.Application,
            [ApplicationLogoHeightChanged] = AuditActionTypes.Application,
            [ApplicationLoginPanelChanged] = AuditActionTypes.Application,
            [ApplicationTwoFactorRequirementChanged] = AuditActionTypes.Application,
            [ApplicationDelegationOpened] = AuditActionTypes.Application,
            [ApplicationDelegationClosed] = AuditActionTypes.Application,
            [ApplicationDelegationRequestLimitChanged] = AuditActionTypes.Application,
            [ApplicationDefaultMemberRoleChanged] = AuditActionTypes.Application,
            [ApplicationAccessModeChanged] = AuditActionTypes.Application,

            [OrganizationOwnershipTransferInitiated] = AuditActionTypes.OrganizationManagement,
            [OrganizationOwnershipTransferred] = AuditActionTypes.OrganizationManagement,
            [OrganizationProvisionedForApplication] = AuditActionTypes.OrganizationManagement,
            [OrganizationDeleted] = AuditActionTypes.OrganizationManagement,

            [ApiKeyCreated] = AuditActionTypes.ApiKeyManagement,
            [ApiKeyRevoked] = AuditActionTypes.ApiKeyManagement,
            [ApiKeyRotated] = AuditActionTypes.ApiKeyManagement,
            [MachineKeyCreated] = AuditActionTypes.ApiKeyManagement,
            [MachineKeyRevoked] = AuditActionTypes.ApiKeyManagement,
            [MachineOrganizationsReadAllowed] = AuditActionTypes.ApiKeyManagement,
            [MachineOrganizationsReadWithdrawn] = AuditActionTypes.ApiKeyManagement,

            [SystemPrivacyPolicyContentSaved] = AuditActionTypes.System,
            [SystemPrivacyPolicyPublished] = AuditActionTypes.System,
            [SystemPolicyNotificationSent] = AuditActionTypes.System,
            [SystemRetentionSweep] = AuditActionTypes.System
        };

    /// <summary>Every action code, in catalogue order.</summary>
    public static readonly IReadOnlyList<string> All = [.. ByCode.Keys];
}
