-- Notification Types Seed Data
-- System notification types with their variable catalogs and preview sample data.
-- The variable catalog is the contract between calling code and templates; the renderer
-- additionally injects SenderName (from Email settings) into every render model.

DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

-- email-verification (OTP)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000001')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000001',
        N'email-verification',
        N'Email Verification',
        N'One-time code sent to confirm a user''s email address',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"OtpCode","description":"6-digit verification code","example":"123456","required":true},{"name":"ExpirationMinutes","description":"Minutes until the code expires","example":"15","required":true}]',
        N'{"UserName":"Jane Doe","OtpCode":"123456","ExpirationMinutes":15}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created email-verification notification type';
END

-- password-reset (link)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000002')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000002',
        N'password-reset',
        N'Password Reset',
        N'Link-only password reset email',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"ResetLink","description":"Absolute URL of the reset-password page including the token","example":"https://example.com/reset-password#token=SAMPLE","required":true},{"name":"ExpirationMinutes","description":"Minutes until the link expires","example":"60","required":true}]',
        N'{"UserName":"Jane Doe","ResetLink":"https://example.com/reset-password#token=SAMPLE","ExpirationMinutes":60}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created password-reset notification type';
END

-- organization-invitation (link + token)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000003')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000003',
        N'organization-invitation',
        N'Organization Invitation',
        N'Invitation to join an organization, sent to the invitee''s email',
        1,
        N'[{"name":"OrganizationName","description":"Name of the inviting organization","example":"Acme Inc","required":true},{"name":"InviterName","description":"Display name of the user who sent the invitation","example":"John Smith","required":true},{"name":"InvitationLink","description":"Absolute URL of the accept-invitation page including the token","example":"https://example.com/accept-invitation#token=SAMPLE","required":true},{"name":"InvitationToken","description":"Plaintext invitation token for manual entry","example":"SAMPLE-INVITE-TOKEN","required":true},{"name":"ExpiresAt","description":"UTC timestamp when the invitation expires","example":"2026-12-31T23:59:00Z","required":true}]',
        N'{"OrganizationName":"Acme Inc","InviterName":"John Smith","InvitationLink":"https://example.com/accept-invitation#token=SAMPLE","InvitationToken":"SAMPLE-INVITE-TOKEN","ExpiresAt":"2026-12-31T23:59:00Z"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created organization-invitation notification type';
END

-- welcome-email (type only; no template is seeded or published yet)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000004')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000004',
        N'welcome-email',
        N'Welcome Email',
        N'Optional welcome message after successful registration',
        0,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true}]',
        N'{"UserName":"Jane Doe"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created welcome-email notification type';
END

-- ownership-transfer-code (OTP sent to the prospective new owner)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000005')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000005',
        N'ownership-transfer-code',
        N'Ownership Transfer Code',
        N'One-time code emailed to the prospective new owner to confirm an organization ownership transfer',
        1,
        N'[{"name":"TargetName","description":"Prospective new owner display name (recipient)","example":"Jane Doe","required":true},{"name":"OwnerName","description":"Current owner display name (initiator)","example":"John Smith","required":true},{"name":"OrganizationName","description":"Name of the organization being transferred","example":"Acme Inc","required":true},{"name":"OtpCode","description":"6-digit confirmation code","example":"123456","required":true},{"name":"ExpirationMinutes","description":"Minutes until the code expires","example":"15","required":true}]',
        N'{"TargetName":"Jane Doe","OwnerName":"John Smith","OrganizationName":"Acme Inc","OtpCode":"123456","ExpirationMinutes":15}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created ownership-transfer-code notification type';
END

-- ownership-transferred (post-transfer notice to both previous and new owner)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000006')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000006',
        N'ownership-transferred',
        N'Ownership Transferred',
        N'Notice sent to both the previous and the new owner after an organization ownership transfer completes',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"OrganizationName","description":"Name of the transferred organization","example":"Acme Inc","required":true},{"name":"PreviousOwnerName","description":"Display name of the previous owner","example":"John Smith","required":true},{"name":"NewOwnerName","description":"Display name of the new owner","example":"Jane Doe","required":true}]',
        N'{"UserName":"Jane Doe","OrganizationName":"Acme Inc","PreviousOwnerName":"John Smith","NewOwnerName":"Jane Doe"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created ownership-transferred notification type';
END

-- account-deletion-requested (grace acknowledgment with the recovery link)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000007')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000007',
        N'account-deletion-requested',
        N'Account Deletion Requested',
        N'Acknowledgment sent when a user requests account deletion: the grace deadline and how to recover the account',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"GraceEndsAt","description":"UTC timestamp when the recovery window closes","example":"2026-08-26 12:00:00Z","required":true},{"name":"GraceDays","description":"Length of the recovery window in days","example":"30","required":true},{"name":"RecoveryLink","description":"Absolute URL of the account recovery page","example":"https://example.com/account-recovery","required":true}]',
        N'{"UserName":"Jane Doe","GraceEndsAt":"2026-08-26 12:00:00Z","GraceDays":30,"RecoveryLink":"https://example.com/account-recovery"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created account-deletion-requested notification type';
END

-- account-deletion-verification (OTP confirming a deletion request)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000008')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000008',
        N'account-deletion-verification',
        N'Account Deletion Verification',
        N'One-time code confirming an account deletion request (passwordless in-app and the public no-login flow)',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"OtpCode","description":"6-digit verification code","example":"123456","required":true},{"name":"ExpirationMinutes","description":"Minutes until the code expires","example":"15","required":true}]',
        N'{"UserName":"Jane Doe","OtpCode":"123456","ExpirationMinutes":15}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created account-deletion-verification notification type';
END

-- account-deletion-cancelled (recovery confirmation; doubles as a security signal)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000009')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000009',
        N'account-deletion-cancelled',
        N'Account Deletion Cancelled',
        N'Confirmation sent when a pending account deletion is cancelled and the account is restored',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"CancelledAt","description":"UTC timestamp when the deletion was cancelled","example":"2026-08-10 09:30:00Z","required":true}]',
        N'{"UserName":"Jane Doe","CancelledAt":"2026-08-10 09:30:00Z"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created account-deletion-cancelled notification type';
END

-- account-deletion-completed (final notice to the pre-destruction snapshot address)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000010')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000010',
        N'account-deletion-completed',
        N'Account Deletion Completed',
        N'Final confirmation that the account and its personal data were permanently deleted',
        1,
        N'[{"name":"UserName","description":"Recipient display name (pre-destruction snapshot)","example":"Jane Doe","required":true}]',
        N'{"UserName":"Jane Doe"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created account-deletion-completed notification type';
END

-- privacy-policy-updated (material-change notice; sent from the console's policy-versions page)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000011')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000011',
        N'privacy-policy-updated',
        N'Privacy Policy Updated',
        N'Notice that the privacy policy changed, sent to every active user before the change takes effect',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"PolicyVersion","description":"New policy version (YYYY.MM)","example":"2026.07","required":true},{"name":"EffectiveDate","description":"Date the new version takes effect (yyyy-MM-dd)","example":"2026-07-28","required":true},{"name":"PolicyLink","description":"Absolute URL of the privacy-policy page","example":"https://example.com/privacy","required":true}]',
        N'{"UserName":"Jane Doe","PolicyVersion":"2026.07","EffectiveDate":"2026-07-28","PolicyLink":"https://example.com/privacy"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created privacy-policy-updated notification type';
END

-- new-device-sign-in (security notice; raised by LoginResponseBuilder when a
-- sign-in arrives from a device signature the user has not been seen on)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000012')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000012',
        N'new-device-sign-in',
        N'New Device Sign-In',
        N'Security notice that an account was signed into from an unrecognised device',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"DeviceName","description":"Browser and operating system, or empty when unrecognised","example":"Chrome on Windows","required":false},{"name":"IpAddress","description":"Address the sign-in came from","example":"203.0.113.42","required":false},{"name":"SignedInAt","description":"When the sign-in happened (UTC, yyyy-MM-dd HH:mm:ssZ)","example":"2026-08-02 14:05:00Z","required":true},{"name":"SecureAccountLink","description":"Absolute URL of the password-reset page","example":"https://example.com/forgot-password","required":true}]',
        N'{"UserName":"Jane Doe","DeviceName":"Chrome on Windows","IpAddress":"203.0.113.42","SignedInAt":"2026-08-02 14:05:00Z","SecureAccountLink":"https://example.com/forgot-password"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created new-device-sign-in notification type';
END

-- account-deleted-by-admin (an administrator destroyed the account; the person
-- did not ask for it, so this is NOT account-deletion-completed, whose copy
-- says "as you requested")
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000013')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000013',
        N'account-deleted-by-admin',
        N'Account Deleted by Administrator',
        N'Notice that an administrator permanently deleted the account and its personal data',
        1,
        N'[]',
        N'{}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created account-deleted-by-admin notification type';
END

-- sessions-revoked-token-reuse (security notice; a spent refresh token was
-- presented a second time, so every token and session the account held was
-- revoked. Distinct from a voluntary "sign out everywhere": the owner did not
-- ask for this, which is exactly why they have to be told)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000014')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000014',
        N'sessions-revoked-token-reuse',
        N'Sessions Revoked After Token Reuse',
        N'Security notice that all sessions were revoked because an already-used refresh token was presented again',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"IpAddress","description":"Address the replayed token arrived from, or an em dash when unavailable","example":"203.0.113.42","required":false},{"name":"DetectedAt","description":"When the replay was seen (UTC, yyyy-MM-dd HH:mm:ssZ)","example":"2026-08-05 09:14:00Z","required":true},{"name":"SecureAccountLink","description":"Absolute URL of the password-reset page. MUST NOT be a link that restores a session: this notice is sent at the one moment the account may already be under someone else''s control","example":"https://example.com/forgot-password","required":true}]',
        N'{"UserName":"Jane Doe","IpAddress":"203.0.113.42","DetectedAt":"2026-08-05 09:14:00Z","SecureAccountLink":"https://example.com/forgot-password"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created sessions-revoked-token-reuse notification type';
END

-- session-limit-enforced (a sign-in put the account past
-- Session:MaxConcurrentSessions, so its least recently used sessions were
-- ended. NOT sessions-revoked-token-reuse: nothing is suspected here, this is
-- ordinary policy, and copy that implies a breach would be a false alarm. The
-- owner is told anyway — a device dropping out of a signed-in account with no
-- explanation looks exactly like a hijacking)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000015')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000015',
        N'session-limit-enforced',
        N'Signed Out by the Session Limit',
        N'Notice that older sessions were ended because the account reached its concurrent session limit',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"EndedCount","description":"How many sessions were ended","example":"1","required":true},{"name":"EndedDevices","description":"Comma-separated labels of the ended sessions; an em dash stands in for any that could not be named","example":"Safari on iPhone, Firefox on Ubuntu","required":true},{"name":"NewDeviceName","description":"The device that just signed in and triggered the limit, or an em dash when unrecognised","example":"Chrome on Windows","required":false},{"name":"SessionLimit","description":"The configured maximum number of concurrent sessions","example":"5","required":true},{"name":"SignedOutAt","description":"When the sessions were ended (UTC, yyyy-MM-dd HH:mm:ssZ)","example":"2026-08-10 11:42:00Z","required":true},{"name":"ManageSessionsLink","description":"Absolute URL of the profile page where the user can review their sessions. MUST NOT be a one-click action link: mail scanners prefetch links, so anything that ended a session would fire before a human read it","example":"https://example.com/profile","required":true}]',
        N'{"UserName":"Jane Doe","EndedCount":"1","EndedDevices":"Safari on iPhone","NewDeviceName":"Chrome on Windows","SessionLimit":"5","SignedOutAt":"2026-08-10 11:42:00Z","ManageSessionsLink":"https://example.com/profile"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created session-limit-enforced notification type';
END

-- secret-operation-challenge (OTP gating the destructive platform key
-- operations. The operation being confirmed is a declared variable, not
-- flavour text: a reader who cannot tell a signing-key rotation from a
-- gateway-token reset cannot tell a request they made from one they did not.
-- IpAddress and RequestedAt are required for the same reason)
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000016')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000016',
        N'secret-operation-challenge',
        N'Secret Operation Confirmation',
        N'One-time code confirming a destructive platform key operation (regenerate or import the signing key, refresh-token HMAC key, or gateway token)',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"OperationCode","description":"Technical name of the operation being confirmed","example":"GenerateHmacKey","required":true},{"name":"OtpCode","description":"6-digit confirmation code","example":"123456","required":true},{"name":"ExpirationMinutes","description":"Minutes until the code expires","example":"15","required":true},{"name":"IpAddress","description":"Client address the request came from","example":"203.0.113.7","required":true},{"name":"RequestedAt","description":"UTC timestamp of the request","example":"2026-08-10 09:14:00Z","required":true}]',
        N'{"UserName":"Jane Doe","OperationCode":"GenerateHmacKey","OtpCode":"123456","ExpirationMinutes":15,"IpAddress":"203.0.113.7","RequestedAt":"2026-08-10 09:14:00Z"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created secret-operation-challenge notification type';
END

-- password-created (an account that had NO password now has one). Kept apart
-- from password-changed because the two say different things: a rotation is
-- routine, while an external-only account gaining local credentials means the
-- account can now be reached by a means it could not be reached by yesterday.
-- Only the owner can say whether that was them, so the message has to reach them.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000017')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000017',
        N'password-created',
        N'Password Added',
        N'Tells the owner that an account which previously had no password (Google/Apple sign-in only) now has one',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"SetAt","description":"UTC timestamp when the password was added","example":"2026-08-16 09:14:00Z","required":true},{"name":"ManageSecurityLink","description":"Absolute URL of the profile security page","example":"https://example.com/profile?tab=security","required":true},{"name":"PasskeyCount","description":"How many passkeys stay on the account once the password is set (S20)","example":"1","required":true},{"name":"Passkeys","description":"The passkeys that stay: each with Name, CreatedAt and LastUsedAt (UTC; LastUsedAt empty when never used)","example":"[]","required":true}]',
        N'{"UserName":"Jane Doe","SetAt":"2026-08-16 09:14:00Z","ManageSecurityLink":"https://example.com/profile?tab=security","PasskeyCount":0,"Passkeys":[]}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created password-created notification type';
END

-- password-changed (an existing password was replaced, from the profile screen
-- or through a reset link). Both routes end at User.ChangePassword, so one type
-- covers both; the copy deliberately does not guess which was used.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000018')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000018',
        N'password-changed',
        N'Password Changed',
        N'Tells the owner that the account password was replaced, whether from the profile screen or via a reset link',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"ChangedAt","description":"UTC timestamp when the password was replaced","example":"2026-08-16 09:14:00Z","required":true},{"name":"ManageSecurityLink","description":"Absolute URL of the profile security page","example":"https://example.com/profile?tab=security","required":true},{"name":"PasskeyCount","description":"How many passkeys stay on the account after the change (S20)","example":"1","required":true},{"name":"Passkeys","description":"The passkeys that stay: each with Name, CreatedAt and LastUsedAt (UTC; LastUsedAt empty when never used)","example":"[]","required":true}]',
        N'{"UserName":"Jane Doe","ChangedAt":"2026-08-16 09:14:00Z","ManageSecurityLink":"https://example.com/profile?tab=security","PasskeyCount":0,"Passkeys":[]}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created password-changed notification type';
END

-- registration-verification (OTP, verify-first self-registration)
-- Sent to an address that has no account yet, before any Users row exists, so
-- there is no display name to greet by and the catalog carries none. The code
-- is scoped to the pending row, never to a user. A separate type from
-- email-verification on purpose: that one greets an existing user by name and
-- requires UserName.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000019')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000019',
        N'registration-verification',
        N'Registration Verification',
        N'One-time code sent to an address that is creating a new account, before the account exists',
        1,
        N'[{"name":"OtpCode","description":"6-digit verification code","example":"123456","required":true},{"name":"ExpirationMinutes","description":"Minutes until the code expires","example":"5","required":true}]',
        N'{"OtpCode":"123456","ExpirationMinutes":5}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created registration-verification notification type';
END

-- registration-attempt-existing-account (notice, no code)
-- Sent instead of a code when the address cannot be used to create a new
-- account: it already has one, or it is reserved after a deletion. One message
-- covers both so that the two cases cost the same on the wire and in the
-- outbox, and the copy names neither. Written as an ordinary notice, not a
-- security alert - nothing happened to the account - and its only links go to
-- ordinary pages (sign-in, forgotten password), never to a one-click action
-- that a mail scanner's prefetch could fire. No UserName: a reserved address
-- has nobody to greet, and the two cases must render the same.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000020')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000020',
        N'registration-attempt-existing-account',
        N'Registration Attempt on an Existing Address',
        N'Tells the holder of an address that cannot be used for a new account that someone tried to, and how to sign in or reset the password',
        1,
        N'[{"name":"SignInLink","description":"Absolute URL of the sign-in page","example":"https://example.com/login","required":true},{"name":"ResetPasswordLink","description":"Absolute URL of the forgotten-password page","example":"https://example.com/forgot-password","required":true},{"name":"AttemptedAt","description":"UTC timestamp of the attempt","example":"2026-09-10 09:14:00Z","required":true}]',
        N'{"SignInLink":"https://example.com/login","ResetPasswordLink":"https://example.com/forgot-password","AttemptedAt":"2026-09-10 09:14:00Z"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created registration-attempt-existing-account notification type';
END

-- two-factor-changed (a second factor was added, removed or replaced)
-- ONE type for every kind of change, told apart by ChangeKind, so that a new
-- kind is a new template version rather than a new type and a new seed. The
-- kinds seeded today: enabled, disabled, recovery-codes-regenerated,
-- authenticator-replaced, reset-by-administrator. Like password-changed, it is
-- the only thing that tells the owner their second factor moved without them.
-- DeviceName is optional: an administrator's reset has no device of the
-- owner's to name.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000021')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000021',
        N'two-factor-changed',
        N'Two-Factor Authentication Changed',
        N'Tells the owner that two-factor authentication on the account was turned on or off, or that its recovery codes or authenticator were replaced, or that an administrator reset it',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"ChangeKind","description":"What changed: enabled, disabled, recovery-codes-regenerated, authenticator-replaced, reset-by-administrator, email-code-enabled, email-code-disabled, authenticator-replaced-email-code, passkey-registered, passkey-removed, passkey-removed-password-change, passkey-removed-password-reset or passkey-removed-admin-lock","example":"enabled","required":true},{"name":"OccurredAtUtc","description":"UTC timestamp when the change was made","example":"2026-09-19 09:14:00Z","required":true},{"name":"DeviceName","description":"Browser and operating system the change was made from, when known","example":"Chrome on Windows","required":false},{"name":"ManageSecurityLink","description":"Absolute URL of the profile security page","example":"https://example.com/profile?tab=security","required":true},{"name":"PasskeyName","description":"The name of the passkey that stopped working, for the passkey-removed kinds (S20)","example":"Work laptop","required":false},{"name":"PasskeyAddedAt","description":"UTC timestamp when that passkey was added, for the passkey-removed kinds (S20)","example":"2026-09-17 08:00:00Z","required":false},{"name":"PasskeysRemoved","description":"How many passkeys were removed with the factor, for reset-by-administrator (S20)","example":"2","required":false}]',
        N'{"UserName":"Jane Doe","ChangeKind":"enabled","OccurredAtUtc":"2026-09-19 09:14:00Z","DeviceName":"Chrome on Windows","ManageSecurityLink":"https://example.com/profile?tab=security","PasskeyName":"Work laptop","PasskeyAddedAt":"2026-09-17 08:00:00Z","PasskeysRemoved":0}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created two-factor-changed notification type';
END

-- two-factor-bind-code (OTP before an account binds its FIRST second factor)
-- Whoever holds only the password cannot bind an authenticator of their own to
-- an account that has none: the bind also needs this code, sent to the account's
-- confirmed address. It proves the mailbox for that bind only - it is never a
-- second factor and signs nobody in. No link: a code message is read, never
-- clicked. DeviceName and IpAddress are optional: either may be unknown.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000022')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000022',
        N'two-factor-bind-code',
        N'Two-Factor Setup Code',
        N'One-time code an account enters before it turns on its first second factor, sent to its confirmed email address',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"OtpCode","description":"6-digit confirmation code","example":"123456","required":true},{"name":"ExpirationMinutes","description":"Minutes until the code expires","example":"15","required":true},{"name":"RequestedAt","description":"UTC timestamp of the request","example":"2026-10-03 09:14:00Z","required":true},{"name":"DeviceName","description":"Browser and operating system the request came from, when known","example":"Chrome on Windows","required":false},{"name":"IpAddress","description":"Client address the request came from, when known","example":"203.0.113.7","required":false},{"name":"Factor","description":"Which first factor the code finishes adding: authenticator-app or passkey (S20)","example":"authenticator-app","required":true}]',
        N'{"UserName":"Jane Doe","OtpCode":"123456","ExpirationMinutes":15,"RequestedAt":"2026-10-03 09:14:00Z","DeviceName":"Chrome on Windows","IpAddress":"203.0.113.7","Factor":"authenticator-app"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created two-factor-bind-code notification type';
END

-- two-factor-hard-locked (a second factor reached the consecutive-failure limit)
-- ONE type for both audiences, told apart by Audience (owner | administrator):
-- the account's owner, and each administrator who could reset the factor now.
-- Every variable is always known; the template prints what each audience reads.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000023')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000023',
        N'two-factor-hard-locked',
        N'Two-Factor Authentication Locked',
        N'Tells an account''s owner, and the administrators who can reset it, that its second factor accepts no code after too many wrong ones, and the steps out',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"Audience","description":"Who the message is for: owner (the account''s owner) or administrator (an administrator who can reset the factor)","example":"owner","required":true},{"name":"AccountName","description":"Display name of the account whose second factor is locked","example":"Jane Doe","required":true},{"name":"AccountId","description":"Id of the account whose second factor is locked","example":"2f0a5c4e-8b1d-4c39-9a57-1e6d3b2c7f10","required":true},{"name":"AccountLink","description":"Absolute URL of the account''s page in the console","example":"https://example.com/users/2f0a5c4e-8b1d-4c39-9a57-1e6d3b2c7f10","required":true},{"name":"FailedAttempts","description":"Consecutive wrong codes that locked the factor","example":"100","required":true},{"name":"OccurredAtUtc","description":"UTC timestamp when the factor was locked","example":"2026-10-12 09:14:00Z","required":true},{"name":"ResetPasswordLink","description":"Absolute URL of the forgotten-password page","example":"https://example.com/forgot-password","required":true}]',
        N'{"UserName":"Jane Doe","Audience":"owner","AccountName":"Jane Doe","AccountId":"2f0a5c4e-8b1d-4c39-9a57-1e6d3b2c7f10","AccountLink":"https://example.com/users/2f0a5c4e-8b1d-4c39-9a57-1e6d3b2c7f10","FailedAttempts":"100","OccurredAtUtc":"2026-10-12 09:14:00Z","ResetPasswordLink":"https://example.com/forgot-password"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created two-factor-hard-locked notification type';
END

-- two-factor-email-code (the code emailed at sign-in as the second factor)
-- For an account whose second factor is the emailed code: after the password
-- (or a provider) the code is sent with the sign-in's challenge, and again when
-- the person asks for it (D-243). No link: a code message is read, never
-- clicked, and the subject carries no code. IpAddress is optional: the client
-- address may be unknown.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000024')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000024',
        N'two-factor-email-code',
        N'Two-Factor Sign-In Code',
        N'One-time code an account whose second factor is email enters after its password, sent to its email address when asked for',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"OtpCode","description":"6-digit sign-in code","example":"123456","required":true},{"name":"ExpirationMinutes","description":"Minutes until the code expires","example":"10","required":true},{"name":"RequestedAt","description":"UTC timestamp of the request","example":"2026-10-23 09:14:00Z","required":true},{"name":"IpAddress","description":"Client address the request came from, when known","example":"203.0.113.7","required":false},{"name":"Purpose","description":"What the code is for: sign-in, enrollment, switch-off or deletion-recovery","example":"sign-in","required":true}]',
        N'{"UserName":"Jane Doe","OtpCode":"123456","ExpirationMinutes":10,"RequestedAt":"2026-10-23 09:14:00Z","IpAddress":"203.0.113.7","Purpose":"sign-in"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created two-factor-email-code notification type';
END

-- The Purpose variable (S24, review of #107): what the code was emailed for, a
-- closed set the sender fills, which template 24's version 2 words. An update, not
-- the guarded insert above, so a database that already holds the type gains it
-- too; idempotent, it writes only while the catalog lacks the variable.
UPDATE [dbo].[NotificationTypes]
SET [VariablesJson] = N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"OtpCode","description":"6-digit sign-in code","example":"123456","required":true},{"name":"ExpirationMinutes","description":"Minutes until the code expires","example":"10","required":true},{"name":"RequestedAt","description":"UTC timestamp of the request","example":"2026-10-23 09:14:00Z","required":true},{"name":"IpAddress","description":"Client address the request came from, when known","example":"203.0.113.7","required":false},{"name":"Purpose","description":"What the code is for: sign-in, enrollment, switch-off or deletion-recovery","example":"sign-in","required":true}]',
    [SampleDataJson] = N'{"UserName":"Jane Doe","OtpCode":"123456","ExpirationMinutes":10,"RequestedAt":"2026-10-23 09:14:00Z","IpAddress":"203.0.113.7","Purpose":"sign-in"}'
WHERE [Id] = '40000000-0000-0000-0000-000000000024'
  AND [VariablesJson] NOT LIKE N'%"name":"Purpose"%';

-- The passkeys that stay after a password change (S20): template 18's version 2 lists
-- them, so PasskeyCount and Passkeys join the password-changed catalog and sample, and the
-- console's editor names them and its publish gate accepts a version that uses them. An
-- update, not the guarded insert above, so a database that already holds the type gains
-- them too; idempotent, it writes only while the catalog lacks them. The sample has no
-- passkey: a preview shows the notice an account without one receives.
UPDATE [dbo].[NotificationTypes]
SET [VariablesJson] = N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"ChangedAt","description":"UTC timestamp when the password was replaced","example":"2026-08-16 09:14:00Z","required":true},{"name":"ManageSecurityLink","description":"Absolute URL of the profile security page","example":"https://example.com/profile?tab=security","required":true},{"name":"PasskeyCount","description":"How many passkeys stay on the account after the change (S20)","example":"1","required":true},{"name":"Passkeys","description":"The passkeys that stay: each with Name, CreatedAt and LastUsedAt (UTC; LastUsedAt empty when never used)","example":"[]","required":true}]',
    [SampleDataJson] = N'{"UserName":"Jane Doe","ChangedAt":"2026-08-16 09:14:00Z","ManageSecurityLink":"https://example.com/profile?tab=security","PasskeyCount":0,"Passkeys":[]}'
WHERE [Id] = '40000000-0000-0000-0000-000000000018'
  AND [VariablesJson] NOT LIKE N'%"name":"PasskeyCount"%';

-- The passkeys that stay once a first password is set (S20, REVIEW 150 F12): template 17's
-- version 2 lists them, as template 18's does, so PasskeyCount and Passkeys join the
-- password-created catalog and sample. An update, not the guarded insert above, so a
-- database that already holds the type gains them too; idempotent, it writes only while
-- the catalog lacks them. The sample has no passkey.
UPDATE [dbo].[NotificationTypes]
SET [VariablesJson] = N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"SetAt","description":"UTC timestamp when the password was added","example":"2026-08-16 09:14:00Z","required":true},{"name":"ManageSecurityLink","description":"Absolute URL of the profile security page","example":"https://example.com/profile?tab=security","required":true},{"name":"PasskeyCount","description":"How many passkeys stay on the account once the password is set (S20)","example":"1","required":true},{"name":"Passkeys","description":"The passkeys that stay: each with Name, CreatedAt and LastUsedAt (UTC; LastUsedAt empty when never used)","example":"[]","required":true}]',
    [SampleDataJson] = N'{"UserName":"Jane Doe","SetAt":"2026-08-16 09:14:00Z","ManageSecurityLink":"https://example.com/profile?tab=security","PasskeyCount":0,"Passkeys":[]}'
WHERE [Id] = '40000000-0000-0000-0000-000000000017'
  AND [VariablesJson] NOT LIKE N'%"name":"PasskeyCount"%';

-- The passkey a passkey-removed kind names (S20, REVIEW 150 F12): template 21's version 3
-- tells the owner which passkey the system revoked and when it was added, so PasskeyName
-- and PasskeyAddedAt join the two-factor-changed catalog and sample (optional: only those
-- kinds carry them), and ChangeKind's description names every kind. PasskeysRemoved joins
-- them (REVIEW-FIXES 150 F16): how many passkeys an administrator's reset removed, which the
-- reset-by-administrator wording names only above 0. An update, not the guarded insert
-- above, so a database that already holds the type gains them too; idempotent, it writes
-- only while the catalog lacks PasskeysRemoved, the newest of them.
UPDATE [dbo].[NotificationTypes]
SET [VariablesJson] = N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"ChangeKind","description":"What changed: enabled, disabled, recovery-codes-regenerated, authenticator-replaced, reset-by-administrator, email-code-enabled, email-code-disabled, authenticator-replaced-email-code, passkey-registered, passkey-removed, passkey-removed-password-change, passkey-removed-password-reset or passkey-removed-admin-lock","example":"enabled","required":true},{"name":"OccurredAtUtc","description":"UTC timestamp when the change was made","example":"2026-09-19 09:14:00Z","required":true},{"name":"DeviceName","description":"Browser and operating system the change was made from, when known","example":"Chrome on Windows","required":false},{"name":"ManageSecurityLink","description":"Absolute URL of the profile security page","example":"https://example.com/profile?tab=security","required":true},{"name":"PasskeyName","description":"The name of the passkey that stopped working, for the passkey-removed kinds (S20)","example":"Work laptop","required":false},{"name":"PasskeyAddedAt","description":"UTC timestamp when that passkey was added, for the passkey-removed kinds (S20)","example":"2026-09-17 08:00:00Z","required":false},{"name":"PasskeysRemoved","description":"How many passkeys were removed with the factor, for reset-by-administrator (S20)","example":"2","required":false}]',
    [SampleDataJson] = N'{"UserName":"Jane Doe","ChangeKind":"enabled","OccurredAtUtc":"2026-09-19 09:14:00Z","DeviceName":"Chrome on Windows","ManageSecurityLink":"https://example.com/profile?tab=security","PasskeyName":"Work laptop","PasskeyAddedAt":"2026-09-17 08:00:00Z","PasskeysRemoved":0}'
WHERE [Id] = '40000000-0000-0000-0000-000000000021'
  AND [VariablesJson] NOT LIKE N'%"name":"PasskeysRemoved"%';

-- Which factor the bind code finishes adding (S20, REVIEW 150 F11): template 22's version 2
-- words the code for an authenticator app (version 1's words) or a passkey, so Factor joins
-- the two-factor-bind-code catalog and sample. An update, not the guarded insert above, so
-- a database that already holds the type gains it too; idempotent, it writes only while
-- the catalog lacks it. The sample is the app's.
UPDATE [dbo].[NotificationTypes]
SET [VariablesJson] = N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"OtpCode","description":"6-digit confirmation code","example":"123456","required":true},{"name":"ExpirationMinutes","description":"Minutes until the code expires","example":"15","required":true},{"name":"RequestedAt","description":"UTC timestamp of the request","example":"2026-10-03 09:14:00Z","required":true},{"name":"DeviceName","description":"Browser and operating system the request came from, when known","example":"Chrome on Windows","required":false},{"name":"IpAddress","description":"Client address the request came from, when known","example":"203.0.113.7","required":false},{"name":"Factor","description":"Which first factor the code finishes adding: authenticator-app or passkey (S20)","example":"authenticator-app","required":true}]',
    [SampleDataJson] = N'{"UserName":"Jane Doe","OtpCode":"123456","ExpirationMinutes":15,"RequestedAt":"2026-10-03 09:14:00Z","DeviceName":"Chrome on Windows","IpAddress":"203.0.113.7","Factor":"authenticator-app"}'
WHERE [Id] = '40000000-0000-0000-0000-000000000022'
  AND [VariablesJson] NOT LIKE N'%"name":"Factor"%';

-- email-sign-in-code (OTP, sign-in by emailed code, OI-215)
-- Sent to an address that has an account when someone types it on the sign-in
-- page and chooses the code. The page says the same thing for every address;
-- only this message, read by the mailbox's holder, says there is an account.
-- For an account without a password the code is its first factor. No link: a
-- code message is read, never clicked, and the subject carries no code.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000025')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000025',
        N'email-sign-in-code',
        N'Email Sign-In Code',
        N'One-time code an existing account enters to sign in by email, sent when someone types its address on the sign-in page and chooses the code',
        1,
        N'[{"name":"UserName","description":"Recipient display name, or the address when the account has no name","example":"Jane Doe","required":true},{"name":"OtpCode","description":"6-digit sign-in code","example":"123456","required":true},{"name":"ExpirationMinutes","description":"Minutes until the code expires","example":"15","required":true}]',
        N'{"UserName":"Jane Doe","OtpCode":"123456","ExpirationMinutes":15}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created email-sign-in-code notification type';
END

-- sign-in-no-account (notice, no code, OI-215)
-- Sent instead of a code when someone asks to sign in by emailed code with an
-- address that has no account while new accounts cannot be created. The page
-- says the same thing as for an address with an account; this message is the
-- only place the difference shows, to the mailbox's holder alone. An ordinary
-- notice: nothing happened to any account. Its one link is the ordinary sign-in
-- page. No UserName: there is nobody to greet.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000026')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000026',
        N'sign-in-no-account',
        N'Sign-In Attempt Without an Account',
        N'Tells the holder of an address with no account here that someone asked to sign in with it while new accounts cannot be created, and that no code was sent',
        1,
        N'[{"name":"SignInLink","description":"Absolute URL of the sign-in page","example":"https://example.com/login","required":true},{"name":"AttemptedAt","description":"UTC timestamp of the attempt","example":"2026-10-26 09:14:00Z","required":true}]',
        N'{"SignInLink":"https://example.com/login","AttemptedAt":"2026-10-26 09:14:00Z"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created sign-in-no-account notification type';
END

-- password-removed (security notice, OI-215)
-- Sent when an account's password was removed by its owner from the profile
-- (Reason owner). The account then signs in with a code sent to this address. No
-- secret; the link goes to the ordinary security page, never to a one-click undo a
-- mail scanner's prefetch could fire.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000027')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000027',
        N'password-removed',
        N'Password Removed',
        N'Tells an account owner that the account''s password was removed by its owner, and that it now signs in with a code sent by email',
        1,
        N'[{"name":"UserName","description":"Recipient display name, or the address when the account has no name","example":"Jane Doe","required":true},{"name":"Reason","description":"Why the password was removed: owner (the owner removed it)","example":"owner","required":true},{"name":"RemovedAt","description":"UTC timestamp when the password was removed","example":"2026-10-26 09:14:00Z","required":true},{"name":"ManageSecurityLink","description":"Absolute URL of the profile security page","example":"https://example.com/profile?tab=security","required":true}]',
        N'{"UserName":"Jane Doe","Reason":"owner","RemovedAt":"2026-10-26 09:14:00Z","ManageSecurityLink":"https://example.com/profile?tab=security"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created password-removed notification type';
END

-- A database seeded before 2026-12-21 describes a second Reason, sent when the first
-- sign-in by code removed a password. Confirming an address keeps the password now, so
-- nothing sends it. An update, not the guarded insert above, so a database that already
-- holds the type stops describing it; idempotent, and only the seeded words are replaced.
UPDATE [dbo].[NotificationTypes]
SET [Description] = REPLACE([Description], N' was removed, by the owner or because a sign-in by code proved the address for the first time, and that', N' was removed by its owner, and that'),
    [VariablesJson] = REPLACE([VariablesJson], N' or set-before-address-proven (set before the address was proven, retired by the first sign-in by code)', N'')
WHERE [Id] = '40000000-0000-0000-0000-000000000027'
  AND [VariablesJson] LIKE N'% or set-before-address-proven (set before the address was proven, retired by the first sign-in by code)%';

-- unusual-sign-in (security notice, S25)
-- Sent only while Risk:Mode is Notify, when a platform sign-in was unusual (a new
-- country, wrong passwords just before it, a dormant account, or a new device on a
-- new network), in place of that sign-in's new-device notice and at most once per
-- person per hour. Names the country and network DB-IP gives for the address (CC BY
-- 4.0, attributed in the body). No secret; the one link is the ordinary password-reset
-- page, never a one-click action a mail scanner's prefetch could fire. The reasons are
-- booleans, so each template words them in its own language.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000028')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000028',
        N'unusual-sign-in',
        N'Unusual Sign-In',
        N'Security notice that a sign-in to the account was unusual (a new country, wrong passwords just before it, a dormant account, or a new device on a new network), naming where it came from',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"NewCountry","description":"true when the sign-in came from a country the account had not signed in from recently","example":"true","required":true},{"name":"NewDeviceOnNewNetwork","description":"true when a new device signed in from a network the account had not used recently","example":"false","required":true},{"name":"AfterFailures","description":"true when wrong passwords were entered for the account just before the sign-in","example":"true","required":true},{"name":"Dormant","description":"true when the account had not been used for a long time before the sign-in","example":"false","required":true},{"name":"CountryName","description":"Country of the address (English name from DB-IP); empty when unknown","example":"Germany","required":false},{"name":"NetworkName","description":"Network (autonomous system) of the address, as DB-IP names it; empty when unknown","example":"Example Telecom","required":false},{"name":"IpAddress","description":"Address the sign-in came from","example":"203.0.113.42","required":false},{"name":"DeviceName","description":"Browser and operating system, or a dash when unrecognised","example":"Chrome on Windows","required":false},{"name":"SignedInAt","description":"When the sign-in happened (UTC, yyyy-MM-dd HH:mm:ssZ)","example":"2026-12-07 14:05:00Z","required":true},{"name":"SecureAccountLink","description":"Absolute URL of the password-reset page","example":"https://example.com/forgot-password","required":true}]',
        N'{"UserName":"Jane Doe","NewCountry":true,"NewDeviceOnNewNetwork":false,"AfterFailures":true,"Dormant":false,"CountryName":"Germany","NetworkName":"Example Telecom","IpAddress":"203.0.113.42","DeviceName":"Chrome on Windows","SignedInAt":"2026-12-07 14:05:00Z","SecureAccountLink":"https://example.com/forgot-password"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created unusual-sign-in notification type';
END

-- account-changed-by-admin (notice, 2026-12-21)
-- An administrator locked, unlocked, deactivated, activated or deleted the account, changed its
-- details, or gave or took a role or a permission. One type for all of them, worded by
-- ChangeKind. No secret; it says "an administrator", never which one, and never the reason of a
-- lock, which is written for colleagues and kept in the audit log.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000029')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000029',
        N'account-changed-by-admin',
        N'Account Changed by Administrator',
        N'Tells a person what an administrator did to their account: locked, unlocked, deactivated, activated or deleted it, changed its details, or gave or took a role or a permission',
        1,
        N'[{"name":"UserName","description":"Recipient display name","example":"Jane Doe","required":true},{"name":"ChangeKind","description":"What was done: locked, unlocked, deactivated, activated, deleted, updated, role-given, role-removed, permission-given or permission-removed","example":"role-given","required":true},{"name":"OccurredAtUtc","description":"When it was done (UTC, yyyy-MM-dd HH:mm:ssZ)","example":"2026-12-21 18:05:00Z","required":true},{"name":"LockedUntilUtc","description":"When a lock ends by itself (UTC); empty when it has no end, and for every other kind","example":"2026-12-22 18:05:00Z","required":false},{"name":"NameChanged","description":"true when the name was among the details changed","example":"false","required":true},{"name":"PhoneChanged","description":"true when the phone number was among them","example":"false","required":true},{"name":"LanguageChanged","description":"true when the language was among them","example":"false","required":true},{"name":"TimeZoneChanged","description":"true when the time zone was among them","example":"false","required":true},{"name":"PictureChanged","description":"true when the picture was set or removed","example":"false","required":true},{"name":"RoleName","description":"The role given or taken; empty for every other kind","example":"Auditor","required":false},{"name":"PermissionName","description":"The permission given or taken; empty for every other kind","example":"View Users","required":false},{"name":"ApplicationName","description":"The application the role or permission is for; empty when it is for the platform","example":"Example Shop","required":false},{"name":"AccountLink","description":"Absolute URL of the person''s own page; empty when they can no longer sign in","example":"https://example.com/profile","required":false}]',
        N'{"UserName":"Jane Doe","ChangeKind":"role-given","OccurredAtUtc":"2026-12-21 18:05:00Z","LockedUntilUtc":null,"NameChanged":false,"PhoneChanged":false,"LanguageChanged":false,"TimeZoneChanged":false,"PictureChanged":false,"RoleName":"Auditor","PermissionName":null,"ApplicationName":"Example Shop","AccountLink":"https://example.com/profile"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created account-changed-by-admin notification type';
END

-- account-created-by-admin (welcome, 2026-12-22)
-- An administrator added the person without a password: the account is ready, and they sign in
-- with a code sent to this address. A plain button to the sign-in page and a link to the security
-- page; no secret, so nothing in it signs anybody in.
IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTypes] WHERE [Id] = '40000000-0000-0000-0000-000000000030')
BEGIN
    INSERT INTO [dbo].[NotificationTypes] ([Id], [Code], [Name], [Description], [IsSystem], [VariablesJson], [SampleDataJson], [IsActive], [CreatedAt], [CreatedBy])
    VALUES (
        '40000000-0000-0000-0000-000000000030',
        N'account-created-by-admin',
        N'Account Created by Administrator',
        N'Welcomes a person an administrator added without a password: the account is ready, and they sign in with a code sent to this address',
        1,
        N'[{"name":"UserName","description":"Recipient display name, or the address when the account has no name yet","example":"Jane Doe","required":true},{"name":"SignInLink","description":"Absolute URL of the sign-in page","example":"https://example.com/login","required":true},{"name":"ManageSecurityLink","description":"Absolute URL of the security page, where a password or a passkey can be added","example":"https://example.com/profile?tab=security","required":true}]',
        N'{"UserName":"Jane Doe","SignInLink":"https://example.com/login","ManageSecurityLink":"https://example.com/profile?tab=security"}',
        1, GETUTCDATE(), @SystemUserId);
    PRINT 'Created account-created-by-admin notification type';
END
GO
