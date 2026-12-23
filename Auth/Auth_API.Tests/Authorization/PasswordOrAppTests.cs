using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Authentication.DisableTwoFactor;
using Auth.Application.Features.Roles.GrantRolePermission;
using Auth.Application.Features.Users.AssignRole;
using Auth.Application.Features.Users.GrantUserPermission;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Authorization;

/// <summary>
/// Authority over the platform and an account that has neither a password nor an authenticator app
/// never meet (OI-341): not when the authority is given (T9), and not when the app goes (T10).
/// </summary>
public class PasswordOrAppTests
{
    private static readonly Guid Giver = Guid.NewGuid();
    private static readonly Guid Person = Guid.NewGuid();
    private static readonly Guid Session = Guid.NewGuid();

    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IRoleRepository> _roles = new();
    private readonly Mock<IPermissionRepository> _permissions = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<ITwoFactorStateStore> _store = new();
    private readonly Guid _application = Guid.NewGuid();

    public PasswordOrAppTests()
    {
        _permissions.Setup(r => r.GetUserEffectivePermissionsAsync(Giver, It.IsAny<CancellationToken>())).ReturnsAsync(["*"]);
        _permissions.Setup(r => r.GetUserEffectivePermissionsAsync(Person, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _applications.Setup(r => r.GetByIdAsync(_application, It.IsAny<CancellationToken>())).ReturnsAsync(TestHelpers.CreateApplication(id: _application));
    }

    private PasswordOrAppGuard Guard() => TestHelpers.CreatePasswordOrAppGuard(_store.Object, _permissions.Object);

    /// <summary>What the account has: "nothing", or any of "password", "app" and "passkey".</summary>
    private void ThePersonHas(string factors)
    {
        _users.Setup(r => r.GetByIdAsync(Person, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUser(
                id: Person, passwordHash: factors.Contains("password") ? "hash" : null, twoFactorEnabled: factors.Contains("app")));
        _store.Setup(s => s.GetQualifyingFactorsAsync(Person, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QualifyingSecondFactors(Totp: factors.Contains("app"), Passkey: factors.Contains("passkey")));
        _store.Setup(s => s.HasPlatformRoleHolderWithoutFactorAsync(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, bool countPasskeys, CancellationToken _) =>
                !factors.Contains("app") && !(countPasskeys && factors.Contains("passkey")));
        _store.Setup(s => s.HasPlatformRoleHolderWithoutPasswordOrAppAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(!factors.Contains("password") && !factors.Contains("app"));
    }

    /// <summary>The guard of <c>TwoFactor:EnforceForPlatformAdmins</c>, beside this one, while passkeys run.</summary>
    private PlatformGrantFactorGuard FactorGuard(bool enforcing)
    {
        var policy = new Mock<IPlatformMfaPolicy>();
        policy.SetupGet(p => p.IsEnforcing).Returns(enforcing);
        return new PlatformGrantFactorGuard(
            policy.Object, _store.Object, TestHelpers.UsableFactors(_store.Object, passkeysRun: true), Mock.Of<ILogger<PlatformGrantFactorGuard>>());
    }

    // ── T9: the authority is given ───────────────────────────────────────────

    private async Task<IErrorOr> GiveAsync(string door, bool enforcing, Guid? inside = null, bool active = true)
    {
        var addedToARole = door == "a permission added to their role";
        var permission = TestHelpers.CreatePermission(code: "users:read", applicationId: addedToARole ? inside : null, isActive: active);
        var role = TestHelpers.CreateRole(applicationId: addedToARole ? inside : null);
        _roles.Setup(r => r.GetByIdAsync(role.Id, It.IsAny<CancellationToken>())).ReturnsAsync(role);
        _permissions.Setup(r => r.GetByIdAsync(permission.Id, It.IsAny<CancellationToken>())).ReturnsAsync(permission);
        _permissions.Setup(r => r.GetRolePermissionsAsync(role.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(addedToARole ? [] : [permission]);

        return door switch
        {
            "a role" => await new AssignRoleCommandHandler(
                    _users.Object, _roles.Object, _applications.Object, _permissions.Object, Held.GrantGuard(_permissions), FactorGuard(enforcing),
                    Guard(), GrantProofs.Given(), TestHelpers.CreateApplicationAccessWriter(), Mock.Of<IPublisher>(), Mock.Of<ILogger<AssignRoleCommandHandler>>())
                .Handle(new AssignRoleCommand(Person, role.Id, ApplicationId: inside) { AssignedBy = Giver }, default),
            "a permission" => await new GrantUserPermissionCommandHandler(
                    _users.Object, _permissions.Object, _applications.Object, Held.GrantGuard(_permissions), FactorGuard(enforcing), Guard(),
                    GrantProofs.Given(), TestHelpers.CreateApplicationAccessWriter(), Mock.Of<IPublisher>(), Mock.Of<ILogger<GrantUserPermissionCommandHandler>>())
                .Handle(new GrantUserPermissionCommand(Person, permission.Id, inside) { GrantedBy = Giver }, default),
            "a permission added to their role" => await new GrantRolePermissionCommandHandler(
                    _roles.Object, _permissions.Object, Held.GrantGuard(_permissions), FactorGuard(enforcing), Guard(), GrantProofs.Given(),
                    Mock.Of<IPublisher>(), Mock.Of<ILogger<GrantRolePermissionCommandHandler>>())
                .Handle(new GrantRolePermissionCommand(role.Id, permission.Id) { GrantedBy = Giver }, default),
            _ => throw new ArgumentOutOfRangeException(nameof(door), door, null),
        };
    }

    private void VerifyWritten(Times times)
    {
        var written = _roles.Invocations.Concat(_users.Invocations).Concat(_permissions.Invocations)
            .Count(call => call.Method.Name is "AssignToUserAsync" or "GrantPermissionAsync" or "GrantToRoleAsync");
        times.Validate(written).Should().BeTrue($"{written} grants were written");
    }

    public static TheoryData<string> Doors => new("a role", "a permission", "a permission added to their role");

    /// <remarks>
    /// Deliberate breaks, verified red: the guard asked only while two-step verification is required; the
    /// holders of the role not asked about.
    /// </remarks>
    [Theory]
    [MemberData(nameof(Doors))]
    public async Task AuthorityOverThePlatform_NeverReachesAnAccountWithNeither(string door)
    {
        var code = door == "a permission added to their role"
            ? RoleErrors.HolderNeedsPasswordOrApp.Code
            : UserErrors.PlatformAuthorityNeedsPasswordOrApp.Code;

        // Required of administrators or not, and with a passkey, which passes the other guard.
        foreach (var (enforcing, has) in new[] { (false, "nothing"), (false, "passkey"), (true, "passkey") })
        {
            ThePersonHas(has);

            var result = await GiveAsync(door, enforcing);

            var error = result.Errors.Should().ContainSingle($"{door}, the account has {has}, required: {enforcing}").Subject;
            error.Code.Should().Be(code);
            error.Type.Should().Be(ErrorType.Conflict);
        }

        ThePersonHas("nothing");
        (await GiveAsync(door, enforcing: true)).IsError.Should().BeTrue();
        VerifyWritten(Times.Never());
    }

    [Theory]
    [MemberData(nameof(Doors))]
    public async Task EitherOfTheTwo_IsEnough(string door)
    {
        foreach (var (enforcing, has) in new[] { (false, "password"), (false, "app"), (true, "app") })
        {
            ThePersonHas(has);

            var result = await GiveAsync(door, enforcing);

            result.IsError.Should().BeFalse($"{door}, the account has {has}, required: {enforcing}: {result.Errors?.FirstOrDefault().Code}");
        }

        VerifyWritten(Times.Exactly(3));
    }

    /// <summary>Inside an application, and what carries nothing active, is no authority over the platform.</summary>
    [Theory]
    [MemberData(nameof(Doors))]
    public async Task WhatReachesNoPlatformToken_IsGivenToAnybody(string door)
    {
        ThePersonHas("nothing");

        (await GiveAsync(door, enforcing: false, inside: _application)).IsError.Should().BeFalse($"{door} inside an application");
        if (door != "a permission added to their role") // which refuses an inactive permission to every role
        {
            (await GiveAsync(door, enforcing: false, active: false)).IsError.Should().BeFalse($"{door}: it carries nothing active");
        }

        _store.Verify(s => s.HasPlatformRoleHolderWithoutPasswordOrAppAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// The holders of a role, in one read: the platform token's own predicates, whoever has neither the
    /// password nor the app. Of the deleted accounts, the ones whose owner may still recover them: nobody
    /// can give any other a password or take its role, so counting it would leave no way out. A deletion
    /// that is running counts: when it fails, the account waits for its owner again.
    /// </summary>
    /// <remarks>Deliberate breaks, verified red: every deleted account counted; a running deletion left out.</remarks>
    [Fact]
    public async Task TheHoldersOfARole_AreOneRead_ByThePlatformTokensPredicates()
    {
        var roleId = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1, scalarFor: _ => true);

        (await new TwoFactorStateStore(db).HasPlatformRoleHolderWithoutPasswordOrAppAsync(roleId, CancellationToken.None)).Should().BeTrue();

        var command = db.Commands.Should().ContainSingle().Subject;
        command.Parameters["RoleId"].Should().Be(roleId);
        command.Parameters["PendingGrace"].Should().Be((int)AccountDeletionStatus.PendingGrace);
        command.Parameters["Processing"].Should().Be((int)AccountDeletionStatus.Processing);
        System.Text.RegularExpressions.Regex.Replace(command.CommandText.Replace("[", "").Replace("]", ""), @"\s+", " ").Trim().Should().Be(
            "SELECT CAST(CASE WHEN EXISTS ( SELECT 1 FROM dbo.UserRoles ur INNER JOIN dbo.Roles r ON r.Id = ur.RoleId "
            + "WHERE ur.RoleId = @RoleId AND ur.ApplicationId IS NULL AND r.ApplicationId IS NULL AND ur.IsActive = 1 AND r.IsActive = 1 "
            + "AND (ur.ExpiresAt IS NULL OR ur.ExpiresAt > GETUTCDATE()) "
            + "AND EXISTS ( SELECT 1 FROM dbo.Users u WHERE u.Id = ur.UserId AND u.PasswordHash IS NULL "
            + "AND (u.IsDeleted = 0 OR EXISTS ( SELECT 1 FROM dbo.AccountDeletionRequests d WHERE d.UserId = u.Id AND d.Status IN (@PendingGrace, @Processing)))) "
            + "AND NOT EXISTS ( SELECT 1 FROM dbo.TwoFactorAuth WHERE UserId = ur.UserId AND IsEnabled = 1)) THEN 1 ELSE 0 END AS BIT)");
    }

    // ── T10: the app goes ────────────────────────────────────────────────────

    private readonly Mock<ISecondFactorVerifier> _verifier = new();

    private Task<ErrorOr<Success>> SwitchOffAsync()
    {
        var recent = new Mock<IReauthenticationGuard>();
        recent.Setup(g => g.EnsureRecentSignInAsync(Person, Session, It.IsAny<CancellationToken>())).ReturnsAsync(new RecentSession(Session, "A laptop"));

        return new DisableTwoFactorCommandHandler(
                recent.Object, TestHelpers.CreatePlatformMfaPolicy(enforce: false), _verifier.Object, _store.Object, _users.Object,
                Mock.Of<ICredentialRevocationService>(), Mock.Of<IDomainEventDispatcher>(),
                new FirstFactorEmailProofPolicy(TestHelpers.CreateOptions(new EmailSettings { Enabled = true })), Guard(),
                Mock.Of<ILogger<DisableTwoFactorCommandHandler>>())
            .Handle(new DisableTwoFactorCommand(Person, "123456", false, Session, null, "203.0.113.7"), default);
    }

    private void ThePersonHoldsOnThePlatform(params string[] codes) =>
        _permissions.Setup(r => r.GetUserEffectivePermissionsAsync(Person, It.IsAny<CancellationToken>())).ReturnsAsync(codes);

    /// <remarks>Deliberate break, verified red: the condition dropped.</remarks>
    [Fact]
    public async Task AnAdministratorWithoutAPassword_KeepsTheApp_AndNoAttemptIsCounted()
    {
        ThePersonHas("app");
        ThePersonHoldsOnThePlatform("users:read");

        var result = await SwitchOffAsync();

        result.FirstError.Should().Be(TwoFactorErrors.AppNeededWithoutPassword);
        _verifier.VerifyNoOtherCalls();
        _store.Verify(s => s.TryDisableAsync(It.IsAny<Guid>(), It.IsAny<SecondFactorProof>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>With a password, or with nothing on the platform, the app is theirs to switch off.</summary>
    [Theory]
    [InlineData("password and app", "users:read")]
    [InlineData("app", null)]
    public async Task EverybodyElse_ReachesTheirCode(string has, string? holds)
    {
        ThePersonHas(has);
        ThePersonHoldsOnThePlatform(holds is null ? [] : [holds]);
        _verifier.Setup(v => v.ReserveAsync(Person, true, It.IsAny<CancellationToken>())).ReturnsAsync(UserErrors.TwoFactorNotEnabled);

        (await SwitchOffAsync()).FirstError.Should().Be(UserErrors.TwoFactorNotEnabled);

        _verifier.Verify(v => v.ReserveAsync(Person, true, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>The authority given while the code was being checked is seen before the app goes.</summary>
    /// <remarks>Deliberate break, verified red: the account not looked at again.</remarks>
    [Fact]
    public async Task AuthorityThatArrivesWhileTheCodeIsChecked_IsSeenBeforeTheAppGoes()
    {
        ThePersonHas("app");
        _permissions.SetupSequence(r => r.GetUserEffectivePermissionsAsync(Person, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]).ReturnsAsync(["users:read"]);
        var reserved = new SecondFactorReservation(new TwoFactorSnapshot(Person, "v2:secret", "[]", isEnabled: true, failedAttempts: 0, lockedUntil: null));
        _verifier.Setup(v => v.ReserveAsync(Person, true, It.IsAny<CancellationToken>())).ReturnsAsync(reserved);
        _verifier.Setup(v => v.VerifyAsync(reserved, "123456", SecondFactorMethod.Totp, It.IsAny<CancellationToken>())).ReturnsAsync(SecondFactorProof.Totp(1));

        (await SwitchOffAsync()).FirstError.Should().Be(TwoFactorErrors.AppNeededWithoutPassword);

        _store.Verify(s => s.TryDisableAsync(It.IsAny<Guid>(), It.IsAny<SecondFactorProof>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── The wiring no unit test runs ─────────────────────────────────────────

    [Fact]
    public void TheApi_RegistersTheGuard() =>
        File.ReadAllText(Path.Combine(Infrastructure.ApiSourceScan.SolutionDirectory(), "Auth_API", "Program.cs"))
            .Should().Contain("AddScoped<Auth.Application.Common.PasswordOrAppGuard>()");
}
