namespace Auth.Domain.Constants;

/// <summary>
/// Stable codes of the seeded notification types. Calling code references types
/// by code (never by GUID); the codes must match the NotificationTypes seed data.
/// </summary>
public static class NotificationTypeCodes
{
    public const string EmailVerification = "email-verification";
    public const string PasswordReset = "password-reset";
    public const string OrganizationInvitation = "organization-invitation";
    public const string WelcomeEmail = "welcome-email";
    public const string OwnershipTransferCode = "ownership-transfer-code";
    public const string OwnershipTransferred = "ownership-transferred";
    public const string AccountDeletionRequested = "account-deletion-requested";
    public const string AccountDeletionVerification = "account-deletion-verification";
    public const string AccountDeletionCancelled = "account-deletion-cancelled";
    public const string AccountDeletionCompleted = "account-deletion-completed";

    /// <summary>
    /// An administrator permanently destroyed the account. Deliberately a
    /// SEPARATE type from <see cref="AccountDeletionCompleted"/>, whose copy
    /// says "as you requested" — true of the self-service path and false here.
    /// Telling someone their own deletion request was honoured when an admin
    /// deleted them is a worse disclosure than sending nothing.
    /// </summary>
    public const string AccountDeletedByAdmin = "account-deleted-by-admin";
    public const string PrivacyPolicyUpdated = "privacy-policy-updated";
    public const string NewDeviceSignIn = "new-device-sign-in";

    /// <summary>
    /// A spent refresh token was presented a second time, so every token and
    /// session the account held was revoked. Distinct from a voluntary
    /// "sign out everywhere": the owner did not ask for this and was signed out
    /// of every device on the strength of a suspicion, which is precisely why
    /// they have to hear about it.
    /// </summary>
    public const string SessionsRevokedTokenReuse = "sessions-revoked-token-reuse";

    /// <summary>
    /// A sign-in pushed the account past Session:MaxConcurrentSessions, so its
    /// least recently used sessions were ended to make room. Separate from
    /// <see cref="SessionsRevokedTokenReuse"/>, which reports a suspected theft:
    /// this one is ordinary policy, and telling someone their account may be
    /// compromised when they simply signed in on a fifth device would be a false
    /// alarm. The owner still has to hear it — a device signed out without them
    /// touching it looks exactly like an intrusion until it is explained.
    /// </summary>
    public const string SessionLimitEnforced = "session-limit-enforced";

    /// <summary>
    /// A one-time code confirming a destructive secret operation — regenerating
    /// or importing the RSA signing key, the refresh-token HMAC key, or the
    /// gateway token. Sent to the administrator who asked for it, and to nobody
    /// else: the point is that holding the console session is not enough.
    /// </summary>
    public const string SecretOperationChallenge = "secret-operation-challenge";

    /// <summary>
    /// A password was added to an account that had none — an external-only (Google, Apple)
    /// sign-up acquiring local credentials. A SEPARATE type from
    /// <see cref="PasswordChanged"/> on purpose: the account did not merely rotate a secret,
    /// it became reachable by a second means it was not reachable by before, and only the
    /// owner can say whether that was them.
    /// </summary>
    public const string PasswordCreated = "password-created";

    /// <summary>
    /// An existing password was replaced, whether from the profile screen or through a reset
    /// link. Until this type existed the system changed passwords in total silence.
    /// </summary>
    public const string PasswordChanged = "password-changed";

    /// <summary>
    /// The one-time code that starts a self-registration, sent to an address that
    /// has no account yet. A SEPARATE type from <see cref="EmailVerification"/> on
    /// purpose: that one greets an existing user by name and confirms an address
    /// an account already holds, while this one is the only thing standing between
    /// a stranger's typing and a Users row — no row, no name, no account exists
    /// when it is sent. Its rendered body carries the live code, so it is a
    /// sensitive type and its outbox body is redacted like every other OTP.
    /// </summary>
    public const string RegistrationVerification = "registration-verification";

    /// <summary>
    /// Sent instead of a code when the typed address cannot be used to create a
    /// new account: it already belongs to one, or it is reserved after a deletion.
    /// ONE type for both cases, so that the two cost the same on the wire and in
    /// the outbox and the copy names neither; the response to the caller is the
    /// same as for a free address. Written as an ordinary notice rather than a
    /// security alert — nothing happened to the account — with links to ordinary
    /// pages only, never to a one-click action a mail scanner's prefetch could fire.
    /// </summary>
    public const string RegistrationAttemptExistingAccount = "registration-attempt-existing-account";

    /// <summary>
    /// The second factor on the account moved: two-factor authentication was turned on or
    /// off, its recovery codes or authenticator were replaced, or an administrator reset it.
    /// ONE type for every kind of change, told apart by the <c>ChangeKind</c> variable, so a
    /// new kind is a new template version rather than a new type. Like
    /// <see cref="PasswordChanged"/>, it is the only message that tells the owner a credential
    /// changed without them.
    /// </summary>
    public const string TwoFactorChanged = "two-factor-changed";

    /// <summary>
    /// The code an account must enter before it binds its FIRST second factor,
    /// emailed to its confirmed address. It proves the mailbox, so whoever holds
    /// only the password cannot bind an authenticator of their own. Its rendered
    /// body carries the live code, so it is a sensitive type, and it carries no
    /// link: a code message is read, never clicked.
    /// </summary>
    public const string TwoFactorBindCode = "two-factor-bind-code";

    /// <summary>
    /// The account's second factor reached the consecutive-failure limit and accepts no
    /// code until it is reset. Sent to the account's owner — whoever got that far knows
    /// the password, so reset it now — and to the administrators who could reset the
    /// factor. ONE type, told apart by the <c>Audience</c> variable (<c>owner</c> or
    /// <c>administrator</c>), each recipient getting its own message. No secret, no
    /// address, no device.
    /// </summary>
    public const string TwoFactorHardLocked = "two-factor-hard-locked";

    /// <summary>
    /// The code an account whose second factor is email enters after its password or a
    /// provider: sent with the sign-in's challenge, and again when the person asks for
    /// it (S24, D-243). Its rendered body
    /// carries the live code, so it is a sensitive type; it carries no link, and its
    /// subject no code.
    /// </summary>
    public const string TwoFactorEmailCode = "two-factor-email-code";

    /// <summary>
    /// The code an existing account enters to sign in by email (OI-215), sent when
    /// someone types its address on the sign-in page and chooses the code. The page
    /// says the same thing for every address; only this message, read by the
    /// mailbox's holder, says there is an account. Its rendered body carries the
    /// live code, so it is a sensitive type; no link, and no code in the subject.
    /// </summary>
    public const string EmailSignInCode = "email-sign-in-code";

    /// <summary>
    /// The notice sent instead of a code when someone asks to sign in by email with an
    /// address that has no account here while new accounts cannot be created (OI-215).
    /// No code and no secret; its only link is the ordinary sign-in page.
    /// </summary>
    public const string SignInNoAccount = "sign-in-no-account";

    /// <summary>
    /// Tells the owner that the account's password was removed (OI-215): by the owner
    /// from the profile, or because a sign-in by code proved the address for the first
    /// time and the password had been set before that. No secret.
    /// </summary>
    public const string PasswordRemoved = "password-removed";

    /// <summary>
    /// Tells the owner that a platform sign-in to the account was unusual (S25, AD7):
    /// a new country, wrong passwords just before it, an account dormant for months, or a
    /// new device on a new network. Sent only while <c>Risk:Mode</c> is <c>Notify</c>, in
    /// place of that sign-in's new-device notice, at most once per person per hour. Names
    /// the country and network the IP data gives for the address; no secret, and no link
    /// but the ordinary password-reset page.
    /// </summary>
    public const string UnusualSignIn = "unusual-sign-in";

    /// <summary>
    /// Tells a person what an administrator did to their account: locked it, deactivated it, deleted
    /// it, changed its details, or gave or took a role or a permission. Which of them is its
    /// <c>ChangeKind</c> (<see cref="AccountChangeKinds"/>). No secret, never the administrator's
    /// name, and never the reason of a lock, which is written for colleagues. The permanent
    /// deletion has a notice of its own (<see cref="AccountDeletedByAdmin"/>).
    /// </summary>
    public const string AccountChangedByAdmin = "account-changed-by-admin";

    /// <summary>
    /// Welcomes a person an administrator added to the platform without a password: the account is
    /// ready, and they sign in with a code sent to this address. It carries a plain button to the
    /// sign-in page and a link to the security page, and no secret: nothing in it signs anybody in.
    /// Sent when the account is created and again on request.
    /// </summary>
    public const string AccountCreatedByAdmin = "account-created-by-admin";

    /// <summary>
    /// System types that back critical auth flows; their global templates must
    /// always have a published version and cannot be unpublished or deleted.
    /// </summary>
    public static readonly IReadOnlyList<string> SystemCodes =
        [
            EmailVerification, PasswordReset, OrganizationInvitation, OwnershipTransferCode, OwnershipTransferred,
            AccountDeletionRequested, AccountDeletionVerification, AccountDeletionCancelled, AccountDeletionCompleted,
            AccountDeletedByAdmin,
            PrivacyPolicyUpdated,
            // A security notice: if its template were ever unpublished, the
            // account owner would silently stop hearing about new sign-ins.
            NewDeviceSignIn,
            // Likewise: unpublishing this one would mean accounts get signed
            // out of every device over a suspected theft, in silence.
            SessionsRevokedTokenReuse,
            // And this one: a device dropping out of a signed-in account with no
            // explanation is indistinguishable from being hijacked.
            SessionLimitEnforced,
            // Unpublishing this one would leave the platform's signing keys
            // behind a confirmation code that can never be delivered — the
            // operation would be unavailable rather than unprotected, but the
            // control is not something an operator should be able to switch off
            // from the template screen either way.
            SecretOperationChallenge,
            // Both password notices: an account's credentials changing without its owner
            // hearing about it is the quietest possible takeover, and these are the only
            // messages that break that silence.
            PasswordCreated,
            PasswordChanged,
            // And its removal (OI-215): an account turned code-only without its
            // owner hearing about it is the same quiet takeover.
            PasswordRemoved,
            // The same silence for the second factor: switching it off is the step an
            // attacker who already holds the password takes next.
            TwoFactorChanged,
            // Without its published template no account can bind its first second
            // factor while email is on: the code could never be delivered.
            TwoFactorBindCode,
            // A second factor locked for good with nobody told: the owner would not
            // learn that their password is known, and no administrator that a reset
            // is waiting for them.
            TwoFactorHardLocked,
            // An account whose second factor is email cannot finish signing in
            // without the code, so its template is never an operator's to remove.
            TwoFactorEmailCode,
            // Self-registration cannot begin without the code, and the notice is
            // the only thing that tells an account owner someone typed their
            // address into the sign-up form. Neither is an operator's to switch off.
            RegistrationVerification,
            RegistrationAttemptExistingAccount,
            // An account without a password cannot sign in without the code, and
            // the notice is the only answer an address without an account gets
            // (OI-215). Neither is an operator's to switch off.
            EmailSignInCode,
            SignInNoAccount,
            // The notice of an unusual sign-in (S25) replaces the new-device notice under
            // Notify: unpublishing it would leave that sign-in with no notice at all. Not in
            // SensitiveContentCodes: it carries no secret, and an administrator must be able
            // to read what an owner was told (AD11).
            UnusualSignIn,
            // Whoever administers the platform could otherwise switch off the one message that
            // tells people what administrators do to their accounts.
            AccountChangedByAdmin,
            // The only way a person added without a password learns that the account exists.
            AccountCreatedByAdmin
        ];

    /// <summary>
    /// Placeholder stored in place of a sensitive rendered body once it no
    /// longer needs to exist (after delivery), and returned by the delivery-log
    /// read model for sensitive types in every status.
    /// </summary>
    public const string RedactedBody = "[redacted]";

    /// <summary>
    /// Types whose rendered bodies carry live one-time secrets — OTP codes or
    /// tokenized links that grant access on their own. Their outbox rows keep
    /// the body only while dispatch still needs it: it is replaced with
    /// <see cref="RedactedBody"/> the moment delivery succeeds, and the admin
    /// delivery log never returns it regardless of status (least privilege —
    /// an email-verification code, for one, signs the recipient in). Their
    /// subject follows the bodies when the template it was made from names one
    /// of those secrets, and is shown as it is when it names none.
    /// </summary>
    public static readonly IReadOnlySet<string> SensitiveContentCodes = new HashSet<string>
    {
        EmailVerification,
        PasswordReset,
        OrganizationInvitation,
        OwnershipTransferCode,
        AccountDeletionVerification,
        SecretOperationChallenge,
        // The code that lets a stranger's address become an account. The notice
        // that goes to an existing owner is deliberately NOT here: it carries no
        // secret, only links to ordinary pages, and an admin reading the delivery
        // log has to be able to see what an owner was told.
        RegistrationVerification,
        // The code that lets an account bind its first second factor. The notice
        // that a factor changed is NOT here: it carries no secret.
        TwoFactorBindCode,
        // The code that completes a sign-in whose second factor is email.
        TwoFactorEmailCode,
        // The code that signs an existing account in by email (OI-215). The notice
        // to an address without an account is NOT here: it carries no secret.
        EmailSignInCode,
    };

    /// <summary>
    /// Types that are useless unless they are really delivered: the person waits on
    /// the page for the code. With <c>Email:Enabled</c> false the email channel
    /// refuses them, so their outbox rows retry and then end Dead, redacted, instead
    /// of being marked Sent with nothing sent. Every other type keeps the channel's
    /// development behaviour (logged, reported as sent).
    /// </summary>
    public static readonly IReadOnlySet<string> DeliveryRequiredCodes = new HashSet<string>
    {
        TwoFactorEmailCode,
    };
}
