using Auth.Domain.Constants;
using ErrorOr;

namespace Auth.Domain.Errors;

/// <summary>
/// Domain errors related to user operations.
/// </summary>
public static class UserErrors
{
    public static Error NotFound(Guid userId) => Error.NotFound(
        code: "User.NotFound",
        description: $"User with ID '{userId}' was not found.",
        metadata: new() { ["args"] = new object[] { userId } });

    public static Error NotFoundByEmail(string email) => Error.NotFound(
        code: "User.NotFoundByEmail",
        description: $"User with email '{email}' was not found.",
        metadata: new() { ["args"] = new object[] { email } });

    public static Error DuplicateEmail(string email) => Error.Conflict(
        code: "User.DuplicateEmail",
        description: $"A user with email '{email}' already exists.",
        metadata: new() { ["args"] = new object[] { email } });

    /// <summary>
    /// The public sign-up door is shut by configuration. Returned before any
    /// work is done, so the refusal costs no password hash, no row and no
    /// email — and before the duplicate-email check, so a closed server answers
    /// every address identically and tells no one who is registered here.
    /// </summary>
    public static Error SelfRegistrationClosed => Error.Forbidden(
        code: "User.SelfRegistrationClosed",
        description: "New accounts cannot be created on this server.");

    /// <summary>
    /// The verify-first registration wrote and confirmed the account, and
    /// then could not issue its first session. Not a failure of the
    /// registration — the account exists and the ordinary sign-in works —
    /// and the one code the completion screen routes to "sign in" on, so a
    /// person who did everything right is never sent back to the code screen
    /// for an account that is already theirs.
    /// </summary>
    public static Error AccountCreatedSignInRequired => Error.Conflict(
        code: "User.AccountCreatedSignInRequired",
        description: "Your account was created, but the sign-in could not be completed. Please sign in with your new password.");

    /// <summary>
    /// A provider identity that matches no account here, on a server that does
    /// not create accounts from providers. Distinct from
    /// <see cref="SelfRegistrationClosed"/> because the person did authenticate
    /// successfully — with Google or Apple — and needs to know that the missing
    /// piece is an account, not a credential.
    /// </summary>
    public static Error ExternalRegistrationClosed => Error.Forbidden(
        code: "User.ExternalRegistrationClosed",
        description: "This provider account is not linked to any account on this server, and new accounts cannot be created from a provider.");

    /// <summary>
    /// The invitation door is shut by configuration. Returned before the token is
    /// looked up, so a closed server cannot be used to test whether a token is
    /// real.
    /// </summary>
    /// <remarks>
    /// The message tells the holder their invitation is not the problem, because
    /// it is not: they hold a genuine one and nothing they can do will redeem it
    /// here. Someone at the organization has to be told, and the message points
    /// there rather than leaving them retrying.
    /// </remarks>
    public static Error InvitationRegistrationClosed => Error.Forbidden(
        code: "User.InvitationRegistrationClosed",
        description: "Accounts cannot be created from invitations on this server. Ask the organization that invited you to add you another way.");

    /// <summary>
    /// The sign-in by emailed code (OI-215) is unavailable because this server sends
    /// no email (<c>Email:Enabled</c> off): nothing could deliver the code. Answered
    /// before the address is so much as looked up, so every address gets it.
    /// </summary>
    public static Error EmailCodeSignInUnavailable => Error.Forbidden(
        code: "User.EmailCodeSignInUnavailable",
        description: "Signing in with a code sent by email is not available on this server.");

    /// <summary>
    /// The account has no password, so there is none to remove (OI-215).
    /// </summary>
    public static Error PasswordNotSet => Error.Conflict(
        code: "User.PasswordNotSet",
        description: "This account has no password.");

    /// <summary>
    /// The password cannot be removed while this server sends no email (OI-215,
    /// D-215-3 condition 2): an account without a password signs in only with a code
    /// emailed to it, so it would have no way in.
    /// </summary>
    public static Error PasswordRemovalRequiresEmail => Error.Conflict(
        code: "User.PasswordRemovalRequiresEmail",
        description: "The password cannot be removed while this server does not send email: the account could not sign in without it.");

    /// <summary>
    /// The password cannot be removed while the emailed code is the account's second
    /// factor (OI-215): after a sign-in by emailed code that factor would prove the
    /// same mailbox again. The way on is to switch the emailed code off, or to use an
    /// authenticator app, first.
    /// </summary>
    public static Error PasswordRemovalBlockedByEmailCodeFactor => Error.Conflict(
        code: "User.PasswordRemovalBlockedByEmailCodeFactor",
        description: "The password cannot be removed while the second step of signing in is a code sent by email. Turn that off, or use an authenticator app, first.");

    /// <summary>
    /// The password cannot be removed from an account that holds platform authority
    /// unless its authenticator app is bound (D-110-1): without both, the mailbox alone
    /// would open an administrator's account.
    /// </summary>
    public static Error PasswordRemovalRequiresAuthenticatorApp => Error.Conflict(
        code: "User.PasswordRemovalRequiresAuthenticatorApp",
        description: "The password cannot be removed from an account with platform administration rights unless an authenticator app is set up. Set one up first.");

    /// <summary>
    /// Authority over the platform goes only to an account that has a password or an authenticator
    /// app: with neither, the mailbox alone would open it. The way out is the person's own.
    /// </summary>
    public static Error PlatformAuthorityNeedsPasswordOrApp => Error.Conflict(
        code: "User.PlatformAuthorityNeedsPasswordOrApp",
        description: "This account has neither a password nor an authenticator app, so it cannot be given permissions on the platform. Ask the person to set a password with \"Forgot password\" on the sign-in page, or to add an authenticator app, then try again.");

    public static Error InvalidCredentials => Error.Validation(
        code: "User.InvalidCredentials",
        description: "The provided credentials are invalid.");

    public static Error AccountLocked => Error.Forbidden(
        code: "User.AccountLocked",
        description: "This account has been locked due to multiple failed login attempts.");

    public static Error AccountLockedUntil(DateTime? lockoutEnd) => Error.Forbidden(
        code: lockoutEnd.HasValue ? "User.AccountLockedUntil" : "User.AccountLocked",
        description: lockoutEnd.HasValue
            ? $"This account is locked until {lockoutEnd.Value:u}."
            : "This account has been locked.",
        metadata: lockoutEnd.HasValue
            ? new() { ["args"] = new object[] { lockoutEnd.Value.ToString("u") } }
            : null);

    /// <summary>
    /// The account reached the consecutive-failure limit (the hard lock): waiting
    /// does not end it. The way out the caller can take is a password reset; the
    /// sentence says so, because a lock with no named exit is a dead end.
    /// </summary>
    public static Error AccountLockedResetRequired => Error.Forbidden(
        code: "User.AccountLockedResetRequired",
        description: "This account is locked after too many failed sign-in attempts. Reset your password to unlock it.");

    public static Error AccountInactive => Error.Forbidden(
        code: "User.AccountInactive",
        description: "This account is currently inactive.");

    public static Error AccountPending => Error.Forbidden(
        code: "User.AccountPending",
        description: "This account is pending activation.");

    public static Error EmailNotConfirmed => Error.Forbidden(
        code: "User.EmailNotConfirmed",
        description: "Please confirm your email address before logging in.");

    public static Error PasswordExpired => Error.Forbidden(
        code: "User.PasswordExpired",
        description: "Your password has expired. Please change your password.");

    public static Error MustChangePassword => Error.Forbidden(
        code: "User.MustChangePassword",
        description: "You must change your password before continuing.");

    public static Error InvalidCurrentPassword => Error.Validation(
        code: "User.InvalidCurrentPassword",
        description: "The current password is incorrect.");

    public static Error PasswordRecentlyUsed => Error.Validation(
        code: "User.PasswordRecentlyUsed",
        description: "This password has been used recently. Please choose a different password.");

    public static Error PasswordTooWeak => Error.Validation(
        code: "User.PasswordTooWeak",
        description: "The password does not meet the complexity requirements.");

    public static Error PasswordBreached => Error.Validation(
        code: "User.PasswordBreached",
        description: "This password has appeared in a known data breach. Please choose a different password.");

    public static Error PasswordBreachCheckUnavailable => Error.Failure(
        code: "User.PasswordBreachCheckUnavailable",
        description: "The password security check is temporarily unavailable. Please try again later.");

    /// <summary>
    /// Guards User.SetInitialPassword, which exists only for accounts that have never had a
    /// password (external-only sign-ups). Rotating an existing one is User.ChangePassword,
    /// whose caller proves knowledge of the current password first.
    /// </summary>
    public static Error PasswordAlreadySet => Error.Conflict(
        code: "User.PasswordAlreadySet",
        description: "This account already has a password. Change it instead of setting a new one.");

    public static Error CannotDeleteSystemUser => Error.Forbidden(
        code: "User.CannotDeleteSystemUser",
        description: "System users cannot be deleted.");

    public static Error CannotDeleteOrganizationOwner => Error.Conflict(
        code: "User.CannotDeleteOrganizationOwner",
        description: "This account owns one or more organizations. Transfer their ownership before deleting the account.");

    public static Error CannotDeletePersonalOrganizationWithMembers => Error.Conflict(
        code: "User.CannotDeletePersonalOrganizationWithMembers",
        description: "This account's personal organization still has other members. Remove them before deleting the account.");

    public static Error CannotModifySystemUser => Error.Forbidden(
        code: "User.CannotModifySystemUser",
        description: "System users cannot be modified.");

    /// <summary>
    /// An administrator acting on another account that holds a platform permission
    /// the administrator does not: no administrative action outranks the one who
    /// takes it. The same comparison the two-factor reset makes.
    /// </summary>
    public static Error AuthorityNotCovered => Error.Forbidden(
        code: "User.AuthorityNotCovered",
        description: "This account holds platform permissions you do not hold, so you cannot act on it.");

    /// <summary>
    /// The action would leave no account that can sign in and holds the platform
    /// wildcard <c>*</c>. Handing over is giving <c>*</c> to a second account first,
    /// then acting on this one.
    /// </summary>
    public static Error LastFullAdministrator => Error.Forbidden(
        code: "User.LastFullAdministrator",
        description: "No other account that can sign in, has a password or a linked sign-in, and holds full administration (*) with no end date would remain. Give one such account full administration with no end date first; an assignment that has an end date must be removed and given again without one.");

    public static Error NotSoftDeleted => Error.Conflict(
        code: "User.NotSoftDeleted",
        description: "Only deleted accounts can be permanently removed. Delete the account first.");

    public static Error DeletedUsersViewNotAllowed => Error.Forbidden(
        code: "User.DeletedUsersViewNotAllowed",
        description: "Viewing deleted accounts requires user management permission.");

    public static Error TwoFactorRequired => Error.Forbidden(
        code: "User.TwoFactorRequired",
        description: "Two-factor authentication is required for this account.");

    public static Error InvalidTwoFactorCode => Error.Validation(
        code: "User.InvalidTwoFactorCode",
        description: "The two-factor authentication code is invalid.");

    public static Error TwoFactorAlreadyEnabled => Error.Conflict(
        code: "User.TwoFactorAlreadyEnabled",
        description: "Two-factor authentication is already enabled for this account.");

    public static Error TwoFactorNotEnabled => Error.Validation(
        code: "User.TwoFactorNotEnabled",
        description: "Two-factor authentication is not enabled for this account.");

    public static Error DeletionAlreadyRequested => Error.Conflict(
        code: "User.DeletionAlreadyRequested",
        description: "An account deletion request is already pending for this account.");

    public static Error AccountPendingDeletion(DateTime graceEndsAtUtc) => Error.Forbidden(
        code: "User.AccountPendingDeletion",
        description: $"This account is deactivated and scheduled for deletion on {graceEndsAtUtc:u}. It can be restored until then.",
        metadata: new() { ["args"] = new object[] { graceEndsAtUtc.ToString("u") } });

    public static Error RecoveryWindowExpired => Error.Forbidden(
        code: "User.RecoveryWindowExpired",
        description: "The recovery period for this account has ended. Deletion is being finalized.");

    /// <summary>
    /// The person proved the recovery of their account waiting for deletion, and the deletion
    /// is cancelled — but the account is deactivated, so no session is issued (owner decision
    /// D-151-1 (b)): the account keeps the state it was in. Like
    /// <see cref="AccountCreatedSignInRequired"/>, done but no session: the page shows the
    /// sentence as the outcome and offers the recovery no more.
    /// </summary>
    public static Error DeletionCancelledAccountInactive => Error.Forbidden(
        code: "User.DeletionCancelledAccountInactive",
        description: "Your account will not be deleted. It is deactivated, so you cannot sign in; your administrator can reactivate it.");

    /// <summary>
    /// <see cref="DeletionCancelledAccountInactive"/> for an account that is not activated yet.
    /// </summary>
    public static Error DeletionCancelledAccountPending => Error.Forbidden(
        code: "User.DeletionCancelledAccountPending",
        description: "Your account will not be deleted. It is not activated yet, so you cannot sign in until it is.");

    /// <summary>
    /// <see cref="DeletionCancelledAccountInactive"/> for an account an administrator locked: the
    /// lock stays as it was.
    /// </summary>
    public static Error DeletionCancelledAccountLocked => Error.Forbidden(
        code: "User.DeletionCancelledAccountLocked",
        description: "Your account will not be deleted. An administrator has locked it, so you cannot sign in until it is unlocked.");

    // Request-validation rules (ADR 0001): validators declare these with
    // WithErrorCode, and the validation behavior carries the offending property.

    public static readonly Error FirstNameRequired = Error.Validation(
        code: "User.FirstNameRequired",
        description: "First name is required.");

    public static readonly Error FirstNameTooLong = Error.Validation(
        code: "User.FirstNameTooLong",
        description: "First name must not exceed 100 characters.");

    public static readonly Error IdRequired = Error.Validation(
        code: "User.IdRequired",
        description: "User ID is required.");

    public static readonly Error LastNameRequired = Error.Validation(
        code: "User.LastNameRequired",
        description: "Last name is required.");

    public static readonly Error LastNameTooLong = Error.Validation(
        code: "User.LastNameTooLong",
        description: "Last name must not exceed 100 characters.");

    public static readonly Error LockDurationNotPositive = Error.Validation(
        code: "User.LockDurationNotPositive",
        description: "Lock duration must be greater than 0.");

    public static readonly Error LockReasonRequired = Error.Validation(
        code: "User.LockReasonRequired",
        description: "Reason is required.");

    public static readonly Error LockReasonTooLong = Error.Validation(
        code: "User.LockReasonTooLong",
        description: "Reason must not exceed 500 characters.");

    public static readonly Error PreferredLanguageNotSupported = Error.Validation(
        code: "User.PreferredLanguageNotSupported",
        description: "Preferred language is not supported.");

    public static readonly Error ThemeNotSupported = Error.Validation(
        code: "User.ThemeNotSupported",
        description: "Theme must be one of: light, dark, system.");

    /// <summary>
    /// Whoever holds authority over the platform is listed with the team: the way out is to take the
    /// role or the permission first.
    /// </summary>
    public static readonly Error PlatformAuthorityStaysInTeam = Error.Conflict(
        code: "User.PlatformAuthorityStaysInTeam",
        description: "This account has permissions on the platform, so it stays in the team's list. Remove its platform roles and permissions first, then move it.");

    public static readonly Error AccountTypeInvalid = Error.Validation(
        code: "User.AccountTypeInvalid",
        description: "Choose an account type: team or user.");

    public static readonly Error TimeZoneInvalid = Error.Validation(
        code: "User.TimeZoneInvalid",
        description: "Time zone must be a valid IANA identifier (e.g. Asia/Riyadh).");

    /// <summary>
    /// A request that gives a role or a permission to several accounts named none, or more than one
    /// request takes.
    /// </summary>
    public static readonly Error BulkSelectionOutOfRange = Error.Validation(
        code: "User.BulkSelectionOutOfRange",
        description: "Choose between 1 and 100 users.");

    /// <summary>
    /// A request that adds several accounts named none, or more than one request takes: the manual
    /// entry, whose passwords are each hashed, takes fewer than the welcome message.
    /// </summary>
    public static readonly Error BulkCreationOutOfRange = Error.Validation(
        code: "User.BulkCreationOutOfRange",
        description: "Add at least one person, and at most 20 by manual entry or 100 with the welcome message.");

    /// <summary>
    /// The accounts an administrator adds sign in, the first time, with a code sent to their
    /// address. With email sending off nothing could deliver it, so none is added.
    /// </summary>
    public static readonly Error SignInNeedsEmailSending = Error.Conflict(
        code: "User.SignInNeedsEmailSending",
        description: "New accounts sign in with a code sent by email, and email sending is off on this server, so none was added.");

    /// <summary>
    /// An account added without a password opens with a code sent to its address alone, so a role that
    /// gives authority over the platform would hand that authority to whoever reads the mailbox.
    /// </summary>
    public static readonly Error WelcomeCannotGivePlatformAuthority = Error.Validation(
        code: "User.WelcomeCannotGivePlatformAuthority",
        description: "A role that gives authority over the platform needs a password: add these people by manual entry.");

    /// <summary>The welcome message of an account that cannot sign in would invite the person to a refusal.</summary>
    public static readonly Error WelcomeNeedsActiveAccount = Error.Conflict(
        code: "User.WelcomeNeedsActiveAccount",
        description: "This account is locked or deactivated. Unlock or activate it before sending the welcome message.");

    /// <summary>
    /// The welcome message tells a person added without a password that the account is ready and opens
    /// with a code. To an account that has a password, or whose owner has signed in, it would say neither.
    /// </summary>
    public static readonly Error WelcomeNotAwaited = Error.Conflict(
        code: "User.WelcomeNotAwaited",
        description: "This account has a password, or its owner has signed in already: the welcome message is not for it.");

    /// <summary>One welcome message an hour per account: the one sent when the account was added counts.</summary>
    public static readonly Error WelcomeSentRecently = Error.Conflict(
        code: "User.WelcomeSentRecently",
        description: "A welcome message went to this account less than an hour ago. It can be sent again an hour after that one.");

    public static Error RoleAlreadyAssigned(string roleName) => Error.Conflict(
        code: "User.RoleAlreadyAssigned",
        description: $"User already has role '{roleName}'.",
        metadata: new() { [ErrorMetadataKeys.Args] = new object[] { roleName } });
}
