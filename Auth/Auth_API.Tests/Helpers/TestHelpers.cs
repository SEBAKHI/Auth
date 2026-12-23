using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;
using ErrorOr;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// Factory methods for creating test entities.
/// These methods properly construct entities using their full constructors
/// since domain entities have immutable properties with private setters.
/// </summary>
public static class TestHelpers
{
    private static readonly Guid SystemUserId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    /// <summary>
    /// Creates a test User entity.
    /// </summary>
    public static User CreateUser(
        Guid? id = null,
        string? email = null,
        string? firstName = null,
        string? lastName = null,
        UserStatus status = UserStatus.Active,
        bool emailConfirmed = true,
        Guid? createdBy = null,
        bool twoFactorEnabled = false,
        string preferredLanguage = "en",
        bool isSystemUser = false,
        bool isDeleted = false,
        DateTime? deletedAt = null,
        string? passwordHash = "TestPasswordHash",
        int failedLoginAttempts = 0,
        DateTime? lockoutEnd = null,
        DateTime? passwordChangedAt = null,
        bool passwordEverChanged = true,
        AccountType accountType = AccountType.User)
    {
        var userId = id ?? Guid.NewGuid();
        var userEmail = email ?? $"user-{userId:N}@test.com";

        return new User(
            id: userId,
            email: userEmail,
            normalizedEmail: userEmail.ToUpperInvariant(),
            passwordHash: passwordHash,
            firstName: firstName ?? "Test",
            lastName: lastName ?? "User",
            displayName: null,
            phoneNumber: null,
            status: status,
            emailConfirmed: emailConfirmed,
            phoneConfirmed: false,
            twoFactorEnabled: twoFactorEnabled,
            failedLoginAttempts: failedLoginAttempts,
            lockoutEnd: lockoutEnd,
            lastLoginAt: null,
            passwordChangedAt: passwordEverChanged ? passwordChangedAt ?? DateTime.UtcNow : null,
            mustChangePassword: false,
            preferredLanguage: preferredLanguage,
            timeZone: "UTC",
            metadata: null,
            isSystemUser: isSystemUser,
            createdAt: DateTime.UtcNow,
            createdBy: createdBy ?? SystemUserId,
            modifiedAt: null,
            modifiedBy: null,
            isDeleted: isDeleted,
            deletedAt: deletedAt,
            accountType: accountType);
    }

    /// <summary>
    /// Creates a test Organization entity.
    /// </summary>
    public static Organization CreateOrganization(
        Guid? id = null,
        string? code = null,
        string? name = null,
        string? description = null,
        string? contactEmail = null,
        Guid? ownerId = null,
        bool isActive = true,
        Guid? createdBy = null,
        string? logoUrl = null)
    {
        var orgId = id ?? Guid.NewGuid();
        var owner = ownerId ?? Guid.NewGuid();

        return new Organization(
            id: orgId,
            code: code ?? $"org-{orgId:N}"[..20],
            name: name ?? "Test Organization",
            description: description,
            logoUrl: logoUrl,
            website: null,
            contactEmail: contactEmail ?? $"contact@{orgId:N}.test.com",
            ownerId: owner,
            isActive: isActive,
            isAutoCreated: false,
            createdAt: DateTime.UtcNow,
            createdBy: createdBy ?? owner,
            modifiedAt: null,
            modifiedBy: null);
    }

    /// <summary>
    /// Creates a test Role entity.
    /// </summary>
    public static Role CreateRole(
        Guid? id = null,
        Guid? applicationId = null,
        string? code = null,
        string? name = null,
        string? description = null,
        bool isActive = true,
        bool isSystem = false,
        Guid? createdBy = null)
    {
        var roleId = id ?? Guid.NewGuid();

        return new Role(
            id: roleId,
            applicationId: applicationId,
            code: code ?? $"ROLE-{roleId:N}"[..20].ToUpperInvariant(),
            name: name ?? "Test Role",
            description: description,
            isActive: isActive,
            isSystem: isSystem,
            createdAt: DateTime.UtcNow,
            createdBy: createdBy ?? SystemUserId,
            modifiedAt: null,
            modifiedBy: null);
    }

    /// <summary>
    /// Creates a test Application entity.
    /// </summary>
    /// <param name="accessMode">
    /// Defaults to <see cref="ApplicationAccessMode.Everyone"/>, not to the
    /// production default. Most tests here exercise something other than the
    /// sign-in gate and would otherwise each need invitation setup to say
    /// nothing about invitations. Tests that DO exercise the gate pass
    /// <see cref="ApplicationAccessMode.Restricted"/> explicitly.
    /// </param>
    public static Application CreateApplication(
        Guid? id = null,
        string? code = null,
        string? name = null,
        string? description = null,
        string? baseUrl = null,
        string? logoUrl = null,
        bool isActive = true,
        Guid? createdBy = null,
        ApplicationAccessMode accessMode = ApplicationAccessMode.Everyone,
        string? logoUrlDark = null)
    {
        var appId = id ?? Guid.NewGuid();

        var application = new Application(
            id: appId,
            code: code ?? $"APP-{appId:N}"[..15].ToUpperInvariant(),
            name: name ?? "Test Application",
            description: description,
            baseUrl: baseUrl ?? "https://test.example.com",
            logoUrl: logoUrl,
            contactEmail: null,
            isActive: isActive,
            allowSelfRegistration: false,
            requireTwoFactor: false,
            requireEmailVerification: false,
            sessionTimeoutMinutes: 60,
            maxConcurrentSessions: 5,
            createdAt: DateTime.UtcNow,
            createdBy: createdBy ?? SystemUserId,
            modifiedAt: null,
            modifiedBy: null,
            accessMode: accessMode);
        application.LoadLogoUrlDark(logoUrlDark);
        return application;
    }

    /// <summary>
    /// Creates a test OrganizationUser (membership) entity.
    /// </summary>
    public static OrganizationUser CreateOrganizationUser(
        Guid? id = null,
        Guid? organizationId = null,
        Guid? userId = null,
        Guid? roleId = null,
        bool isActive = true,
        DateTime? joinedAt = null,
        Guid? invitedBy = null,
        DateTime? expiresAt = null,
        Guid? createdBy = null)
    {
        var membershipId = id ?? Guid.NewGuid();
        var inviter = invitedBy ?? Guid.NewGuid();

        return new OrganizationUser(
            id: membershipId,
            organizationId: organizationId ?? Guid.NewGuid(),
            userId: userId ?? Guid.NewGuid(),
            roleId: roleId ?? Guid.NewGuid(),
            isActive: isActive,
            joinedAt: joinedAt ?? DateTime.UtcNow,
            invitedBy: inviter,
            expiresAt: expiresAt,
            createdAt: DateTime.UtcNow,
            createdBy: createdBy ?? inviter,
            modifiedAt: null,
            modifiedBy: null);
    }

    /// <summary>
    /// Creates a test OrganizationApplication (subscription) entity.
    /// </summary>
    public static OrganizationApplication CreateOrganizationApplication(
        Guid? id = null,
        Guid? organizationId = null,
        Guid? applicationId = null,
        bool isActive = true,
        DateTime? enabledAt = null,
        Guid? enabledBy = null,
        DateTime? expiresAt = null,
        string? subscriptionTier = null,
        Guid? createdBy = null)
    {
        var subscriptionId = id ?? Guid.NewGuid();
        var enabler = enabledBy ?? Guid.NewGuid();

        return new OrganizationApplication(
            id: subscriptionId,
            organizationId: organizationId ?? Guid.NewGuid(),
            applicationId: applicationId ?? Guid.NewGuid(),
            isActive: isActive,
            enabledAt: enabledAt ?? DateTime.UtcNow,
            enabledBy: enabler,
            expiresAt: expiresAt,
            subscriptionTier: subscriptionTier,
            createdAt: DateTime.UtcNow,
            createdBy: createdBy ?? enabler,
            modifiedAt: null,
            modifiedBy: null);
    }

    /// <summary>
    /// Creates a test OrganizationInvitation entity.
    /// </summary>
    public static OrganizationInvitation CreateOrganizationInvitation(
        Guid? id = null,
        Guid? organizationId = null,
        string? email = null,
        Guid? roleId = null,
        string? token = null,
        InvitationStatus status = InvitationStatus.Pending,
        DateTime? expiresAt = null,
        Guid? invitedBy = null,
        DateTime? acceptedAt = null,
        Guid? acceptedByUserId = null,
        DateTime? createdAt = null,
        InvitationApplicationRole? applicationRole = null)
    {
        var invitationId = id ?? Guid.NewGuid();

        return new OrganizationInvitation(
            id: invitationId,
            organizationId: organizationId ?? Guid.NewGuid(),
            email: email ?? $"invited-{invitationId:N}@test.com",
            roleId: roleId ?? Guid.NewGuid(),
            tokenHash: token ?? Convert.ToBase64String(Guid.NewGuid().ToByteArray()),
            status: status,
            expiresAt: expiresAt ?? DateTime.UtcNow.AddDays(7),
            invitedBy: invitedBy ?? Guid.NewGuid(),
            acceptedAt: acceptedAt,
            acceptedByUserId: acceptedByUserId,
            createdAt: createdAt ?? DateTime.UtcNow,
            applicationRole: applicationRole);
    }

    /// <summary>
    /// Creates a test Permission entity.
    /// </summary>
    public static Permission CreatePermission(
        Guid? id = null,
        Guid? applicationId = null,
        string? code = null,
        string? name = null,
        string? description = null,
        Guid? parentId = null,
        byte level = 3,
        bool isWildcard = false,
        bool isActive = true,
        Guid? createdBy = null)
    {
        var permissionId = id ?? Guid.NewGuid();

        return new Permission(
            id: permissionId,
            applicationId: applicationId,
            code: code ?? $"test:permission:{permissionId:N}"[..30],
            name: name ?? "Test Permission",
            description: description,
            parentId: parentId,
            level: level,
            isWildcard: isWildcard,
            isActive: isActive,
            createdAt: DateTime.UtcNow,
            createdBy: createdBy ?? SystemUserId,
            modifiedAt: null,
            modifiedBy: null);
    }

    /// <summary>
    /// Creates a test RefreshToken entity.
    /// </summary>
    public static RefreshToken CreateRefreshToken(
        Guid? id = null,
        Guid? userId = null,
        string? tokenHash = null,
        string? jwtId = null,
        Guid? applicationId = null,
        string? deviceInfo = null,
        string? ipAddress = null,
        DateTime? createdAt = null,
        DateTime? expiresAt = null,
        DateTime? revokedAt = null,
        Guid? revokedBy = null,
        string? replacedByTokenHash = null,
        string? reasonRevoked = null,
        Guid? sessionId = null,
        string? scope = null,
        Guid? idpSessionId = null,
        bool requiresClientAuthentication = false)
    {
        return new RefreshToken(
            id: id ?? Guid.NewGuid(),
            userId: userId ?? Guid.NewGuid(),
            tokenHash: tokenHash ?? Convert.ToBase64String(Guid.NewGuid().ToByteArray()),
            jwtId: jwtId ?? Guid.NewGuid().ToString(),
            sessionId: sessionId,
            applicationId: applicationId,
            deviceInfo: deviceInfo,
            ipAddress: ipAddress ?? "127.0.0.1",
            createdAt: createdAt ?? DateTime.UtcNow,
            expiresAt: expiresAt ?? DateTime.UtcNow.AddDays(7),
            revokedAt: revokedAt,
            revokedBy: revokedBy,
            replacedByTokenHash: replacedByTokenHash,
            reasonRevoked: reasonRevoked,
            scope: scope,
            idpSessionId: idpSessionId,
            requiresClientAuthentication: requiresClientAuthentication);
    }

    /// <summary>
    /// Creates a test UserSession entity.
    /// </summary>
    public static UserSession CreateUserSession(
        Guid? id = null,
        Guid? userId = null,
        Guid? applicationId = null,
        Guid? refreshTokenId = null,
        string? sessionTokenHash = null,
        string? ipAddress = null,
        string? userAgent = null,
        DeviceType deviceType = DeviceType.Desktop,
        string? deviceId = null,
        string? deviceName = null,
        string? deviceHash = null,
        string? location = null,
        DateTime? createdAt = null,
        DateTime? expiresAt = null,
        DateTime? lastActivityAt = null,
        bool isActive = true,
        DateTime? terminatedAt = null,
        string? terminationReason = null,
        Auth.Domain.ValueObjects.AuthenticationMethods methods = default)
    {
        var now = DateTime.UtcNow;
        return new UserSession(
            id: id ?? Guid.NewGuid(),
            userId: userId ?? Guid.NewGuid(),
            applicationId: applicationId ?? Guid.NewGuid(),
            refreshTokenId: refreshTokenId,
            sessionTokenHash: sessionTokenHash ?? Convert.ToBase64String(Guid.NewGuid().ToByteArray()),
            ipAddress: ipAddress ?? "127.0.0.1",
            userAgent: userAgent ?? "TestAgent/1.0",
            deviceType: deviceType,
            deviceId: deviceId,
            deviceName: deviceName,
            deviceHash: deviceHash,
            location: location,
            createdAt: createdAt ?? now,
            expiresAt: expiresAt ?? now.AddHours(24),
            lastActivityAt: lastActivityAt ?? now,
            isActive: isActive,
            terminatedAt: terminatedAt,
            terminationReason: terminationReason,
            methods: methods);
    }

    /// <summary>
    /// Creates a test LoginAttempt entity.
    /// </summary>
    public static LoginAttempt CreateLoginAttempt(
        Guid? id = null,
        Guid? userId = null,
        string? email = null,
        bool isSuccess = true,
        string? failureReason = null,
        string? ipAddress = null,
        string? userAgent = null,
        string? location = null,
        DateTime? attemptedAt = null,
        Guid? applicationId = null)
    {
        return new LoginAttempt(
            id: id ?? Guid.NewGuid(),
            userId: userId,
            email: email ?? "test@example.com",
            isSuccess: isSuccess,
            failureReason: failureReason,
            ipAddress: ipAddress ?? "127.0.0.1",
            userAgent: userAgent ?? "TestAgent/1.0",
            location: location,
            attemptedAt: attemptedAt ?? DateTime.UtcNow,
            applicationId: applicationId);
    }

    /// <summary>
    /// Creates a test PasswordHistory entity.
    /// </summary>
    public static PasswordHistory CreatePasswordHistory(
        Guid? id = null,
        Guid? userId = null,
        string? passwordHash = null,
        DateTime? createdAt = null)
    {
        return new PasswordHistory(
            id: id ?? Guid.NewGuid(),
            userId: userId ?? Guid.NewGuid(),
            passwordHash: passwordHash ?? $"OldHash_{Guid.NewGuid():N}",
            createdAt: createdAt ?? DateTime.UtcNow);
    }

    /// <summary>
    /// Creates a test PasswordResetToken entity.
    /// </summary>
    public static PasswordResetToken CreatePasswordResetToken(
        Guid? id = null,
        Guid? userId = null,
        string? tokenHash = null,
        DateTime? expiresAt = null,
        DateTime? usedAt = null,
        DateTime? createdAt = null)
    {
        return new PasswordResetToken(
            id: id ?? Guid.NewGuid(),
            userId: userId ?? Guid.NewGuid(),
            tokenHash: tokenHash ?? Convert.ToBase64String(Guid.NewGuid().ToByteArray()),
            expiresAt: expiresAt ?? DateTime.UtcNow.AddHours(1),
            usedAt: usedAt,
            createdAt: createdAt ?? DateTime.UtcNow);
    }

    /// <summary>
    /// Creates a test EmailVerificationToken entity.
    /// </summary>
    public static EmailVerificationToken CreateEmailVerificationToken(
        Guid? id = null,
        Guid? userId = null,
        string? otpHash = null,
        string? email = null,
        DateTime? expiresAt = null,
        DateTime? usedAt = null,
        int attemptCount = 0,
        DateTime? createdAt = null)
    {
        return new EmailVerificationToken(
            id: id ?? Guid.NewGuid(),
            userId: userId ?? Guid.NewGuid(),
            otpHash: otpHash ?? Convert.ToBase64String(Guid.NewGuid().ToByteArray()),
            email: email ?? "test@example.com",
            expiresAt: expiresAt ?? DateTime.UtcNow.AddMinutes(15),
            usedAt: usedAt,
            attemptCount: attemptCount,
            createdAt: createdAt ?? DateTime.UtcNow);
    }

    /// <summary>
    /// Creates a test TwoFactorAuth entity.
    /// </summary>
    public static TwoFactorAuth CreateTwoFactorAuth(
        Guid? id = null,
        Guid? userId = null,
        string? secretKey = null,
        string? recoveryCodes = null,
        bool isEnabled = false,
        DateTime? enabledAt = null,
        DateTime? lastUsedAt = null,
        int failedAttempts = 0,
        DateTime? lockedUntil = null,
        DateTime? createdAt = null,
        DateTime? modifiedAt = null)
    {
        return new TwoFactorAuth(
            id: id ?? Guid.NewGuid(),
            userId: userId ?? Guid.NewGuid(),
            secretKey: secretKey ?? "TESTBASE32SECRET",
            recoveryCodes: recoveryCodes,
            isEnabled: isEnabled,
            enabledAt: enabledAt,
            lastUsedAt: lastUsedAt,
            failedAttempts: failedAttempts,
            lockedUntil: lockedUntil,
            createdAt: createdAt ?? DateTime.UtcNow,
            modifiedAt: modifiedAt);
    }

    /// <summary>
    /// Creates a test ApiKey entity.
    /// </summary>
    public static ApiKey CreateApiKey(
        Guid? id = null,
        Guid? applicationId = null,
        string? name = null,
        string? description = null,
        string? keyPrefix = null,
        string? keyHash = null,
        string environment = "production",
        string? keySelector = null,
        IReadOnlyList<string>? allowedIps = null,
        DateTime? createdAt = null,
        Guid? createdBy = null,
        DateTime? expiresAt = null,
        DateTime? lastUsedAt = null,
        DateTime? revokedAt = null,
        Guid? revokedBy = null,
        string? revokeReason = null)
    {
        return new ApiKey(
            id: id ?? Guid.NewGuid(),
            applicationId: applicationId ?? Guid.NewGuid(),
            name: name ?? "Test API Key",
            description: description,
            keyPrefix: keyPrefix ?? "ak_test_",
            keyHash: keyHash ?? Convert.ToBase64String(Guid.NewGuid().ToByteArray()),
            keySelector: keySelector,
            environment: environment,
            allowedIps: Auth.Domain.ValueObjects.IpAllowList.FromStored(allowedIps),
            createdAt: createdAt ?? DateTime.UtcNow,
            createdBy: createdBy ?? SystemUserId,
            expiresAt: expiresAt,
            lastUsedAt: lastUsedAt,
            revokedAt: revokedAt,
            revokedBy: revokedBy,
            revokeReason: revokeReason);
    }

    /// <summary>
    /// Creates a test ApiKeyScope entity.
    /// </summary>
    public static ApiKeyScope CreateApiKeyScope(
        Guid? id = null,
        Guid? apiKeyId = null,
        Guid? permissionId = null,
        DateTime? grantedAt = null,
        Guid? grantedBy = null)
    {
        return new ApiKeyScope(
            id: id ?? Guid.NewGuid(),
            apiKeyId: apiKeyId ?? Guid.NewGuid(),
            permissionId: permissionId ?? Guid.NewGuid(),
            grantedAt: grantedAt ?? DateTime.UtcNow,
            grantedBy: grantedBy ?? SystemUserId);
    }

    /// <summary>
    /// Creates a test WebhookKey entity.
    /// </summary>
    public static WebhookKey CreateWebhookKey(
        Guid? id = null,
        Guid? applicationId = null,
        string? name = null,
        string? description = null,
        string? keyPrefix = null,
        string? keyHash = null,
        string? targetUrl = null,
        string environment = "production",
        DateTime? createdAt = null,
        Guid? createdBy = null,
        DateTime? expiresAt = null,
        DateTime? lastUsedAt = null,
        DateTime? revokedAt = null,
        Guid? revokedBy = null,
        string? revokeReason = null)
    {
        return new WebhookKey(
            id: id ?? Guid.NewGuid(),
            applicationId: applicationId ?? Guid.NewGuid(),
            name: name ?? "Test Webhook Key",
            description: description,
            keyPrefix: keyPrefix ?? "wk_test_",
            keyHash: keyHash ?? Convert.ToBase64String(Guid.NewGuid().ToByteArray()),
            targetUrl: targetUrl ?? "https://webhook.test.com/callback",
            environment: environment,
            createdAt: createdAt ?? DateTime.UtcNow,
            createdBy: createdBy ?? SystemUserId,
            expiresAt: expiresAt,
            lastUsedAt: lastUsedAt,
            revokedAt: revokedAt,
            revokedBy: revokedBy,
            revokeReason: revokeReason);
    }

    /// <summary>
    /// Creates a test AuditLog entity.
    /// </summary>
    public static AuditLog CreateAuditLog(
        Guid? id = null,
        Guid? userId = null,
        Guid? applicationId = null,
        string? actionType = null,
        string? action = null,
        string? entityType = null,
        Guid? entityId = null,
        string? oldValues = null,
        string? newValues = null,
        string? ipAddress = null,
        string? userAgent = null,
        string? additionalData = null,
        bool isSuccess = true,
        string? errorMessage = null,
        DateTime? timestamp = null,
        string? correlationId = null)
    {
        return new AuditLog(
            id: id ?? Guid.NewGuid(),
            userId: userId,
            applicationId: applicationId,
            actionType: actionType ?? "TestAction",
            action: action ?? "test.action",
            entityType: entityType,
            entityId: entityId,
            oldValues: oldValues,
            newValues: newValues,
            ipAddress: ipAddress ?? "127.0.0.1",
            userAgent: userAgent,
            additionalData: additionalData,
            isSuccess: isSuccess,
            errorMessage: errorMessage,
            timestamp: timestamp ?? DateTime.UtcNow,
            correlationId: correlationId);
    }

    /// <summary>
    /// Creates a test UserRole entity.
    /// </summary>
    public static UserRole CreateUserRole(
        Guid? id = null,
        Guid? userId = null,
        Guid? roleId = null,
        Guid? applicationId = null,
        DateTime? assignedAt = null,
        Guid? assignedBy = null,
        DateTime? expiresAt = null,
        bool isActive = true)
    {
        return new UserRole(
            id: id ?? Guid.NewGuid(),
            userId: userId ?? Guid.NewGuid(),
            roleId: roleId ?? Guid.NewGuid(),
            applicationId: applicationId,
            assignedAt: assignedAt ?? DateTime.UtcNow,
            assignedBy: assignedBy ?? SystemUserId,
            expiresAt: expiresAt,
            isActive: isActive);
    }

    /// <summary>
    /// Creates a test UserPermission entity.
    /// </summary>
    public static UserPermission CreateUserPermission(
        Guid? id = null,
        Guid? userId = null,
        Guid? permissionId = null,
        Guid? applicationId = null,
        DateTime? grantedAt = null,
        Guid? grantedBy = null,
        DateTime? expiresAt = null,
        bool isActive = true)
    {
        return new UserPermission(
            id: id ?? Guid.NewGuid(),
            userId: userId ?? Guid.NewGuid(),
            permissionId: permissionId ?? Guid.NewGuid(),
            applicationId: applicationId,
            grantedAt: grantedAt ?? DateTime.UtcNow,
            grantedBy: grantedBy ?? SystemUserId,
            expiresAt: expiresAt,
            isActive: isActive);
    }

    /// <summary>
    /// Creates a test PermissionImplication entity.
    /// </summary>
    public static PermissionImplication CreatePermissionImplication(
        Guid? id = null,
        Guid? permissionId = null,
        Guid? impliedPermissionId = null,
        DateTime? createdAt = null,
        Guid? createdBy = null)
    {
        return new PermissionImplication(
            id: id ?? Guid.NewGuid(),
            permissionId: permissionId ?? Guid.NewGuid(),
            impliedPermissionId: impliedPermissionId ?? Guid.NewGuid(),
            createdAt: createdAt ?? DateTime.UtcNow,
            createdBy: createdBy ?? SystemUserId);
    }

    /// <summary>
    /// Creates a test UserExternalLogin entity.
    /// </summary>
    public static UserExternalLogin CreateUserExternalLogin(
        Guid? id = null,
        Guid? userId = null,
        string? provider = null,
        string? providerUserId = null,
        string? email = null,
        string? name = null,
        string? pictureUrl = null,
        string? providerRefreshTokenEnc = null,
        DateTime? createdAt = null,
        DateTime? modifiedAt = null)
    {
        return new UserExternalLogin(
            id: id ?? Guid.NewGuid(),
            userId: userId ?? Guid.NewGuid(),
            provider: provider ?? "google",
            providerUserId: providerUserId ?? Guid.NewGuid().ToString(),
            email: email ?? "external@test.com",
            name: name ?? "External User",
            pictureUrl: pictureUrl,
            providerRefreshTokenEnc: providerRefreshTokenEnc,
            createdAt: createdAt ?? DateTime.UtcNow,
            modifiedAt: modifiedAt);
    }

    /// <summary>
    /// Creates a test ExternalAuthProvider entity.
    /// </summary>
    public static ExternalAuthProvider CreateExternalAuthProvider(
        Guid? id = null,
        string? code = null,
        string? name = null,
        string? iconUrl = null,
        bool isEnabled = true,
        int displayOrder = 1,
        DateTime? createdAt = null,
        DateTime? modifiedAt = null)
    {
        return new ExternalAuthProvider(
            id: id ?? Guid.NewGuid(),
            code: code ?? "google",
            name: name ?? "Google",
            iconUrl: iconUrl,
            isEnabled: isEnabled,
            displayOrder: displayOrder,
            createdAt: createdAt ?? DateTime.UtcNow,
            modifiedAt: modifiedAt);
    }

    /// <summary>
    /// Creates the real platform-administrator two-factor policy over a store that
    /// answers whether the account has an enabled factor. With the defaults — the
    /// switch off, as shipped — every decision leaves the claims exactly as
    /// resolved, so a test that is not about the policy mints what it always did.
    /// </summary>
    /// <param name="factors">
    /// S20 PR B: the account's factor inventory, when it is not the app alone; it is masked as
    /// usable factors are, so a passkey counts only while <paramref name="passkeysRun"/>.
    /// </param>
    /// <param name="passkeysRun">Whether passkeys run (D-150-4).</param>
    public static Auth.Application.Features.Authentication.Common.PlatformMfaPolicy CreatePlatformMfaPolicy(
        bool enforce = false,
        bool hasEnabledFactor = false,
        ITokenClaimsResolver? claimsResolver = null,
        Auth.Domain.ValueObjects.QualifyingSecondFactors? factors = null,
        bool passkeysRun = false)
    {
        var store = new Mock<Auth.Domain.Interfaces.Repositories.ITwoFactorStateStore>();
        store
            .Setup(s => s.HasEnabledFactorAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(hasEnabledFactor);
        // S20: the policy reads the breakdown; before passkeys the factor was the app alone.
        store
            .Setup(s => s.GetQualifyingFactorsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(factors ?? new Auth.Domain.ValueObjects.QualifyingSecondFactors(Totp: hasEnabledFactor, Passkey: false));

        return new Auth.Application.Features.Authentication.Common.PlatformMfaPolicy(
            UsableFactors(store.Object, passkeysRun),
            claimsResolver ?? Mock.Of<ITokenClaimsResolver>(),
            CreateOptions(new TwoFactorSettings { EnforceForPlatformAdmins = enforce }),
            LoadedSettingsReloader(),
            new Auth.Application.Features.Authentication.Common.EnforcedSettingsWarning(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Auth.Application.Features.Authentication.Common.PlatformMfaPolicy>.Instance);
    }

    /// <summary>
    /// A settings reloader whose database settings have loaded, so the enforcement
    /// switch reads what its options say. S08 PR B: before any load the policy
    /// enforces whatever the files say (fail closed).
    /// </summary>
    public static Auth.Application.SystemSettings.ISystemSettingsReloader LoadedSettingsReloader(bool hasLoaded = true)
    {
        var reloader = new Mock<Auth.Application.SystemSettings.ISystemSettingsReloader>();
        reloader.SetupGet(r => r.HasLoadedSinceStart).Returns(hasLoaded);
        return reloader.Object;
    }

    /// <summary>
    /// The platform-grant guard over a policy that is not enforcing, and a store
    /// that is never asked: what every grant test before S08 PR B ran with.
    /// </summary>
    public static Auth.Application.Common.PlatformGrantFactorGuard CreatePlatformGrantFactorGuard(
        bool enforce = false,
        bool hasEnabledFactor = true)
    {
        var policy = new Mock<IPlatformMfaPolicy>();
        policy.SetupGet(p => p.IsEnforcing).Returns(enforce);

        var store = new Mock<Auth.Domain.Interfaces.Repositories.ITwoFactorStateStore>();
        store
            .Setup(s => s.HasEnabledFactorAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(hasEnabledFactor);
        // S20 PR B: the guard reads the usable factors; before passkeys the factor was the app alone.
        store
            .Setup(s => s.GetQualifyingFactorsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Auth.Domain.ValueObjects.QualifyingSecondFactors(Totp: hasEnabledFactor, Passkey: false));
        store
            .Setup(s => s.HasPlatformRoleHolderWithoutFactorAsync(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(!hasEnabledFactor);

        return new Auth.Application.Common.PlatformGrantFactorGuard(
            policy.Object,
            store.Object,
            UsableFactors(store.Object),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Auth.Application.Common.PlatformGrantFactorGuard>.Instance);
    }

    /// <summary>
    /// The guard that keeps platform authority off an account with neither a password nor an app,
    /// over accounts that all have the app: what every test about something else runs with.
    /// </summary>
    public static Auth.Application.Common.PasswordOrAppGuard CreatePasswordOrAppGuard()
    {
        var store = new Mock<Auth.Domain.Interfaces.Repositories.ITwoFactorStateStore>();
        store
            .Setup(s => s.GetQualifyingFactorsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Auth.Domain.ValueObjects.QualifyingSecondFactors(Totp: true, Passkey: false));

        return CreatePasswordOrAppGuard(store.Object, HoldingNothing());
    }

    /// <summary>The same guard over the reads a test states.</summary>
    public static Auth.Application.Common.PasswordOrAppGuard CreatePasswordOrAppGuard(
        Auth.Domain.Interfaces.Repositories.ITwoFactorStateStore store,
        Auth.Domain.Interfaces.Repositories.IPermissionRepository permissions) =>
        new(store, permissions, Microsoft.Extensions.Logging.Abstractions.NullLogger<Auth.Application.Common.PasswordOrAppGuard>.Instance);

    private static Auth.Domain.Interfaces.Repositories.IPermissionRepository HoldingNothing()
    {
        var permissions = new Mock<Auth.Domain.Interfaces.Repositories.IPermissionRepository>();
        permissions
            .Setup(r => r.GetUserEffectivePermissionsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        return permissions.Object;
    }

    /// <summary>
    /// The usable second factors over <paramref name="store"/> (S20 PR B, D-150-4): the
    /// passkey is masked unless <paramref name="passkeysRun"/>, as on every deployment until
    /// passkeys are switched on.
    /// </summary>
    public static Auth.Application.Features.Passkeys.Common.UsableSecondFactors UsableFactors(
        Auth.Domain.Interfaces.Repositories.ITwoFactorStateStore store,
        bool passkeysRun = false) =>
        new(store, PasskeyTestDoubles.Feature(enabled: passkeysRun));

    /// <summary>
    /// The refusal of a passkey-only administrator (D-S20-4 (ii-s)) as it stands while passkeys
    /// do not run: it reads nothing (its collaborators are strict) and refuses no one, so a door's
    /// test that is not about it runs as before PR B.
    /// </summary>
    public static Auth.Application.Features.Authentication.Common.PasskeyOnlyAdministratorRule PasskeyOnlyAdministratorRuleOff() =>
        new(
            UsableFactors(new Mock<Auth.Domain.Interfaces.Repositories.ITwoFactorStateStore>(MockBehavior.Strict).Object),
            new Auth.Application.Features.Authentication.Common.EmailCodeFullProofRule(
                new Mock<ITokenClaimsResolver>(MockBehavior.Strict).Object),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Auth.Application.Features.Authentication.Common.PasskeyOnlyAdministratorRule>.Instance);

    /// <summary>
    /// The refusal of a passkey-only administrator while passkeys run, over the account's factors
    /// and platform permissions as a test says.
    /// </summary>
    public static Auth.Application.Features.Authentication.Common.PasskeyOnlyAdministratorRule PasskeyOnlyAdministratorRuleOn(
        Auth.Domain.ValueObjects.QualifyingSecondFactors factors,
        bool holdsPlatformAuthority,
        Microsoft.Extensions.Logging.ILogger<Auth.Application.Features.Authentication.Common.PasskeyOnlyAdministratorRule>? logger = null)
    {
        var store = new Mock<Auth.Domain.Interfaces.Repositories.ITwoFactorStateStore>();
        store.Setup(s => s.GetQualifyingFactorsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(factors);
        return PasskeyOnlyAdministratorRuleOver(store, holdsPlatformAuthority, logger);
    }

    /// <summary>
    /// <see cref="PasskeyOnlyAdministratorRuleOn"/> over a store the test holds: while passkeys
    /// run, a rule that is asked always reads the factors, so the store tells whether it was.
    /// </summary>
    public static Auth.Application.Features.Authentication.Common.PasskeyOnlyAdministratorRule PasskeyOnlyAdministratorRuleOver(
        Mock<Auth.Domain.Interfaces.Repositories.ITwoFactorStateStore> store,
        bool holdsPlatformAuthority,
        Microsoft.Extensions.Logging.ILogger<Auth.Application.Features.Authentication.Common.PasskeyOnlyAdministratorRule>? logger = null)
    {
        var claims = new Mock<ITokenClaimsResolver>();
        claims.Setup(c => c.ResolveAsync(It.IsAny<Guid>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TokenClaims([], holdsPlatformAuthority ? ["users.read"] : [], []));

        return new(
            UsableFactors(store.Object, passkeysRun: true),
            new Auth.Application.Features.Authentication.Common.EmailCodeFullProofRule(claims.Object),
            logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<Auth.Application.Features.Authentication.Common.PasskeyOnlyAdministratorRule>.Instance);
    }

    /// <summary>
    /// The shared access writer over the given mocks, or over ones nobody asks about:
    /// a user with no access grant, so a grant at an application's scope creates one.
    /// </summary>
    public static Auth.Application.Common.ApplicationAccessWriter CreateApplicationAccessWriter(
        Mock<Auth.Domain.Interfaces.Repositories.IApplicationAccessRepository>? access = null,
        Mock<MediatR.IPublisher>? publisher = null) =>
        new(
            (access ?? new()).Object,
            (publisher ?? new()).Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Auth.Application.Common.ApplicationAccessWriter>.Instance);

    /// <summary>
    /// Whether the sign-in a builder answers came from a browser (an <c>Origin</c>
    /// header): true by default, as the platform apps sign in (OI-154, D-74-3 (a)).
    /// </summary>
    public static Auth.Application.Interfaces.IBrowserSignInContext BrowserSignIn(bool fromBrowser = true)
        => Mock.Of<Auth.Application.Interfaces.IBrowserSignInContext>(context => context.IsBrowserSignIn == fromBrowser);

    /// <summary>
    /// The request's client address as a builder reads it for the sign-in comparison (S25,
    /// AD2): none by default, which is never compared; a test about the comparison passes the
    /// address and where it was learned.
    /// </summary>
    public static Auth.Application.Interfaces.IRequestClientAddress ClientAddress(
        string? address = null,
        Auth.Domain.Enums.ClientAddressProvenance provenance = Auth.Domain.Enums.ClientAddressProvenance.Socket)
        => Mock.Of<Auth.Application.Interfaces.IRequestClientAddress>(port =>
            port.Current == new Auth.Application.Interfaces.ClientAddress(address, provenance));

    /// <summary>
    /// The request's access token, issued at <paramref name="issuedAtUtc"/> (its <c>iat</c>), or
    /// one naming no time when null. For a guard whose test takes no proof inside the session, the
    /// value does not matter (REVIEW-FIXES 152 F23).
    /// </summary>
    public static Auth.Application.Interfaces.ICurrentAccessToken AccessToken(DateTime? issuedAtUtc)
        => Mock.Of<Auth.Application.Interfaces.ICurrentAccessToken>(token => token.IssuedAtUtc == issuedAtUtc);

    /// <summary>
    /// Creates an options wrapper satisfying IOptions, IOptionsSnapshot and
    /// IOptionsMonitor at once, so tests keep working as production
    /// consumers migrate between the three.
    /// </summary>
    public static TestOptions<T> CreateOptions<T>(T value) where T : class
        => new(value);

    /// <summary>
    /// The real <see cref="Auth.Application.Features.Authentication.Common.AccountLockout"/>
    /// over a repository mock, so a handler test exercises the lock rules (which
    /// statement, with which limits) rather than a stand-in for them. The settings
    /// are normalized as the host normalizes them.
    /// </summary>
    public static IAccountLockout CreateAccountLockout(
        Auth.Domain.Interfaces.Repositories.IUserRepository userRepository,
        PasswordSettings? passwordSettings = null,
        MediatR.IPublisher? publisher = null,
        Microsoft.Extensions.Logging.ILogger<Auth.Application.Features.Authentication.Common.AccountLockout>? logger = null)
    {
        var settings = passwordSettings ?? CreatePasswordSettings();
        PasswordSettingsNormalizer.Apply(settings);

        return new Auth.Application.Features.Authentication.Common.AccountLockout(
            userRepository,
            publisher ?? new Mock<MediatR.IPublisher>().Object,
            TimeProvider.System,
            CreateOptions(settings),
            logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<Auth.Application.Features.Authentication.Common.AccountLockout>.Instance);
    }

    /// <summary>
    /// The real <see cref="Auth.Application.Features.Authentication.Common.PasswordDoor"/> over
    /// the given mocks and the real lockout, so a test of a door that takes a password runs the
    /// lock rules themselves.
    /// </summary>
    public static Auth.Application.Features.Authentication.Common.PasswordDoor CreatePasswordDoor(
        Auth.Domain.Interfaces.Repositories.IUserRepository userRepository,
        Auth.Domain.Interfaces.Repositories.ILoginAttemptRepository loginAttempts,
        IPasswordHasher passwordHasher,
        PasswordSettings? passwordSettings = null,
        Microsoft.Extensions.Logging.ILogger<Auth.Application.Features.Authentication.Common.AccountLockout>? lockoutLogger = null,
        Microsoft.Extensions.Logging.ILogger<Auth.Application.Features.Authentication.Common.PasswordDoor>? logger = null,
        ISignInAllowance? signInAllowance = null)
    {
        var settings = passwordSettings ?? CreatePasswordSettings();

        return new Auth.Application.Features.Authentication.Common.PasswordDoor(
            userRepository,
            loginAttempts,
            passwordHasher,
            CreateAccountLockout(userRepository, settings, logger: lockoutLogger),
            signInAllowance ?? new SignInAllowanceSpy(),
            CreateOptions(settings),
            logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<Auth.Application.Features.Authentication.Common.PasswordDoor>.Instance);
    }

    /// <summary>
    /// The real <see cref="Auth.Application.Features.Authentication.Common.SecondFactorLockout"/>,
    /// so a test of a second-factor path runs with the limit the host applies:
    /// <c>Password:ConsecutiveFailureLimit</c> (100) under Enforce, normalized as the
    /// host normalizes it, or none under Legacy.
    /// </summary>
    public static ISecondFactorLockout CreateSecondFactorLockout(
        PasswordSettings? passwordSettings = null,
        MediatR.IPublisher? publisher = null,
        Microsoft.Extensions.Logging.ILogger<Auth.Application.Features.Authentication.Common.SecondFactorLockout>? logger = null)
    {
        var settings = passwordSettings ?? CreatePasswordSettings();
        PasswordSettingsNormalizer.Apply(settings);

        return new Auth.Application.Features.Authentication.Common.SecondFactorLockout(
            publisher ?? new Mock<MediatR.IPublisher>().Object,
            TimeProvider.System,
            CreateOptions(settings),
            logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<Auth.Application.Features.Authentication.Common.SecondFactorLockout>.Instance);
    }

    /// <summary>
    /// An <see cref="Auth.Application.Features.Authentication.Common.EmailCodeFactorProof"/>
    /// whose every collaborator is strict, for a test of a path that never replaces or
    /// switches off the emailed code (S24): reaching it fails the test loudly.
    /// </summary>
    public static Auth.Application.Features.Authentication.Common.EmailCodeFactorProof CreateUnusedEmailCodeFactorProof() =>
        new(
            Mock.Of<Auth.Domain.Interfaces.Repositories.ITwoFactorChallengeRepository>(MockBehavior.Strict),
            Mock.Of<ISecondFactorVerifier>(MockBehavior.Strict),
            CreateSecondFactorLockout(),
            Mock.Of<IEmailCodeSender>(MockBehavior.Strict),
            new Auth.Application.Features.Authentication.Common.AccountEmailCodeChallenge(
                Mock.Of<Auth.Domain.Interfaces.Repositories.ITwoFactorChallengeRepository>(MockBehavior.Strict),
                Mock.Of<ICredentialHasher>(MockBehavior.Strict),
                Mock.Of<IJwtTokenService>(MockBehavior.Strict)));

    /// <summary>
    /// Fixed-value options usable wherever any of the options interfaces is
    /// expected.
    /// </summary>
    public sealed class TestOptions<T> : IOptions<T>, IOptionsSnapshot<T>, IOptionsMonitor<T> where T : class
    {
        public TestOptions(T value) => Value = value;

        public T Value { get; }

        public T CurrentValue => Value;

        public T Get(string? name) => Value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    /// <summary>
    /// A nonce this server issued, as a provider token carries it. With
    /// <see cref="IssuedExternalNonceCookie"/> it is the pair the default guard
    /// accepts: the guard is always on (S10), so a test that is not about the nonce
    /// sends this pair, as a live browser does.
    /// </summary>
    public const string IssuedExternalNonce = "issued-nonce";

    /// <summary>The cookie half of <see cref="IssuedExternalNonce"/> under the stand-in hasher.</summary>
    public const string IssuedExternalNonceCookie = "hash:issued-nonce";

    /// <summary>
    /// Creates an <see cref="Auth.Application.Features.Authentication.Common.ExternalNonceGuard"/>
    /// for handler tests. It is always enforced: there is no switch to turn it off.
    /// </summary>
    /// <param name="keyService">
    /// The hasher. Defaults to a deterministic stand-in (<c>hash:{value}</c>) so a
    /// test can pair a nonce with its cookie value without reproducing an HMAC.
    /// </param>
    /// <param name="logger">The logger the rejection line goes to; a mock by default.</param>
    public static Auth.Application.Features.Authentication.Common.ExternalNonceGuard CreateExternalNonceGuard(
        ICredentialHasher? keyService = null,
        ILogger<Auth.Application.Features.Authentication.Common.ExternalNonceGuard>? logger = null)
    {
        return new Auth.Application.Features.Authentication.Common.ExternalNonceGuard(
            keyService ?? new FakeCredentialHasher(value => $"hash:{value}"),
            logger ?? new Mock<ILogger<Auth.Application.Features.Authentication.Common.ExternalNonceGuard>>().Object);
    }

    /// <summary>
    /// Creates an <see cref="IPasswordBreachEvaluator"/> that always allows the password
    /// (the breached-password check disabled / no-op), for handler tests not exercising that policy.
    /// </summary>
    public static IPasswordBreachEvaluator CreatePassingBreachEvaluator()
    {
        var mock = new Mock<IPasswordBreachEvaluator>();
        mock.Setup(x => x.EvaluateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success);
        return mock.Object;
    }

    /// <summary>
    /// Creates an <see cref="Auth.Application.Features.Users.Common.IdentifierReservationGuard"/>
    /// over empty tombstones (no identifier is reserved), for handler tests not
    /// exercising the never-recycle policy.
    /// </summary>
    public static Auth.Application.Features.Users.Common.IdentifierReservationGuard CreatePassingReservationGuard()
        => new(
            new Mock<Auth.Domain.Interfaces.Repositories.IAccountDeletionTombstoneRepository>().Object,
            new Mock<Auth.Application.Interfaces.IIdentifierHasher>().Object);

    /// <summary>
    /// Creates test PasswordSettings with sensible defaults.
    /// </summary>
    public static PasswordSettings CreatePasswordSettings(
        int minimumLength = 8,
        bool requireUppercase = true,
        bool requireLowercase = true,
        bool requireDigit = true,
        bool requireSpecialCharacter = true,
        int historyCount = 5,
        int maxFailedAttempts = 5,
        int lockoutDurationMinutes = 15)
    {
        return new PasswordSettings
        {
            MinimumLength = minimumLength,
            RequireUppercase = requireUppercase,
            RequireLowercase = requireLowercase,
            RequireDigit = requireDigit,
            RequireSpecialCharacter = requireSpecialCharacter,
            HistoryCount = historyCount,
            MaxFailedAttempts = maxFailedAttempts,
            LockoutDurationMinutes = lockoutDurationMinutes
        };
    }

    /// <summary>
    /// Creates test SessionSettings with sensible defaults.
    /// </summary>
    public static SessionSettings CreateSessionSettings(
        int lifetimeHours = 24,
        int maxConcurrentSessions = 5,
        bool terminateSessionsOnPasswordChange = true,
        bool terminateSessionsOnPasswordReset = true)
    {
        return new SessionSettings
        {
            LifetimeHours = lifetimeHours,
            MaxConcurrentSessions = maxConcurrentSessions,
            TerminateSessionsOnPasswordChange = terminateSessionsOnPasswordChange,
            TerminateSessionsOnPasswordReset = terminateSessionsOnPasswordReset
        };
    }

    /// <summary>
    /// Creates test GatewaySettings with sensible defaults.
    /// </summary>
    public static GatewaySettings CreateGatewaySettings(
        bool validationEnabled = true,
        string expectedToken = "test-gateway-token",
        string tokenHeaderName = "X-Gateway-Token",
        string[]? exemptPaths = null)
    {
        return new GatewaySettings
        {
            ValidationEnabled = validationEnabled,
            ExpectedToken = expectedToken,
            TokenHeaderName = tokenHeaderName,
            ExemptPaths = exemptPaths ?? new[] { "/.well-known/", "/health" }
        };
    }
}
