using Auth.Application.Common;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Helpers;
using MediatR;
using Microsoft.Extensions.Logging;
using ApplicationEntity = Auth.Domain.Entities.Application;

namespace Auth_API.Tests.ApplicationManagement.DefaultMemberRole;

/// <summary>
/// OI-293 P3, T2, T3, T5 and T6: giving an application's default role at a person's entry. Once
/// per person and application, never in an application that admits its invited users only, never
/// a role that is not usable now, and never at the cost of the entry itself.
/// </summary>
/// <remarks>
/// Deliberate breaks: B1 drop the role check at use (the "not usable now" tests turn red); B2 drop
/// the grant-row check (the "removal sticks" test turns red); B4 drop the open-to-everyone check
/// (the restricted test turns red).
/// </remarks>
public class DefaultMemberRoleGranterTests
{
    private readonly Mock<IApplicationDefaultRoleGrantRepository> _grants = new();
    private readonly Mock<IRoleRepository> _roles = new();
    private readonly Mock<IPermissionRepository> _permissions = new();
    private readonly Mock<IPublisher> _publisher = new();
    private readonly CapturingLogger<DefaultMemberRoleGranter> _log = new();
    private readonly List<RoleAssignedEvent> _assigned = [];
    private readonly List<CancellationToken> _publishTokens = [];

    private readonly ApplicationEntity _application = TestHelpers.CreateApplication(code: "SHOP", accessMode: ApplicationAccessMode.Everyone);
    private readonly Guid _roleId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();

    public DefaultMemberRoleGranterTests()
    {
        _application.LoadDefaultMemberRole(_roleId);
        SetupRole(_application.Id, isActive: true, codes: ["shop:orders:read"]);
        _grants.Setup(r => r.ExistsAsync(_application.Id, _userId, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _grants.Setup(r => r.GrantOnceAsync(_application.Id, _userId, _roleId, WellKnownUserIds.System, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DefaultMemberRoleGrantOutcome.Given);
        _publisher
            .Setup(p => p.Publish(It.IsAny<RoleAssignedEvent>(), It.IsAny<CancellationToken>()))
            .Callback<RoleAssignedEvent, CancellationToken>((assigned, token) =>
            {
                _assigned.Add(assigned);
                _publishTokens.Add(token);
            })
            .Returns(Task.CompletedTask);
    }

    private void SetupRole(Guid? applicationId, bool isActive, string[] codes)
    {
        _roles.Setup(r => r.GetByIdAsync(_roleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateRole(id: _roleId, applicationId: applicationId, name: "Shop member", isActive: isActive));
        _permissions.Setup(r => r.GetRolePermissionsAsync(_roleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(codes.Select(code => TestHelpers.CreatePermission(code: code)).ToList());
    }

    private DefaultMemberRoleGranter Granter() => new(
        _grants.Object,
        new ApplicationRoleUsabilityCheck(_roles.Object, _permissions.Object),
        _publisher.Object,
        _log);

    private Task Enter(CancellationToken cancellationToken = default) =>
        Granter().GrantOnEntryAsync(_application, _userId, cancellationToken);

    private void VerifyNothingRead()
    {
        _grants.Verify(r => r.ExistsAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _roles.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyNothingWritten();
    }

    private void VerifyNothingWritten()
    {
        _grants.Verify(r => r.GrantOnceAsync(
            It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _assigned.Should().BeEmpty();
    }

    // ===== Who receives it =====

    [Fact]
    public async Task AFirstEntry_GivesTheRole_ScopedToTheApplication_ByTheSystem_AndAnnouncesItOnce()
    {
        using var request = new CancellationTokenSource();
        await Enter(request.Token);

        _grants.Verify(r => r.GrantOnceAsync(_application.Id, _userId, _roleId, WellKnownUserIds.System, CancellationToken.None), Times.Once,
            "one short batch, never cancelled by a client gone meanwhile: a committed role must get its audit row");
        var assigned = _assigned.Should().ContainSingle().Subject;
        assigned.UserId.Should().Be(_userId);
        assigned.RoleId.Should().Be(_roleId);
        assigned.RoleName.Should().Be("Shop member");
        assigned.AssignedBy.Should().Be(WellKnownUserIds.System, "role.assigned by System marks this grant alone");
        assigned.ApplicationId.Should().Be(_application.Id);
        _publishTokens.Should().Equal([CancellationToken.None], "after the commit, a client gone must not cancel the audit");
    }

    [Fact]
    public async Task ARestrictedApplication_GivesNothing_AndReadsNothing()
    {
        var restricted = TestHelpers.CreateApplication(accessMode: ApplicationAccessMode.Restricted);
        restricted.LoadDefaultMemberRole(_roleId);

        await Granter().GrantOnEntryAsync(restricted, _userId, CancellationToken.None);

        VerifyNothingRead();
    }

    [Fact]
    public async Task AnApplicationWithoutADefaultRole_ReadsNothing()
    {
        _application.LoadDefaultMemberRole(null);

        await Enter();

        VerifyNothingRead();
    }

    // ===== Once =====

    [Fact]
    public async Task APersonWithAGrantRow_ReceivesNothingMore_SoAnAdministratorsRemovalSticks()
    {
        // The person received the role once; an administrator removed it since. Their row stays.
        _grants.Setup(r => r.ExistsAsync(_application.Id, _userId, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        await Enter();

        _roles.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "the steady-state cost of every later entry is the one read by the primary key");
        VerifyNothingWritten();
    }

    [Fact]
    public async Task APersonWhoAlreadyHoldsTheRole_KeepsTheirAssignment_AndNothingIsAnnounced()
    {
        _grants.Setup(r => r.GrantOnceAsync(_application.Id, _userId, _roleId, WellKnownUserIds.System, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DefaultMemberRoleGrantOutcome.AlreadyHeld);

        await Enter();

        _grants.Verify(r => r.GrantOnceAsync(_application.Id, _userId, _roleId, WellKnownUserIds.System, It.IsAny<CancellationToken>()), Times.Once);
        _assigned.Should().BeEmpty("no role row was written, so no role was assigned");
    }

    [Fact]
    public async Task LosingTheRaceToAConcurrentEntry_AnnouncesNothing()
    {
        _grants.Setup(r => r.GrantOnceAsync(_application.Id, _userId, _roleId, WellKnownUserIds.System, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DefaultMemberRoleGrantOutcome.AlreadyGranted);

        await Enter();

        _assigned.Should().BeEmpty("the other entry gave the role and announced it");
    }

    // ===== Never a role the application could not hold =====

    public static TheoryData<string> UnusableRoles => new()
    {
        "a platform role", "another application's role", "an inactive role", "a role without permissions", "a deleted role",
    };

    [Fact]
    public void UnusableRoles_AreNotEmpty() => UnusableRoles.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(UnusableRoles))]
    public async Task ARoleNotUsableNow_GivesNothing_WritesNoRow_AndWarnsOnce(string unusable)
    {
        switch (unusable)
        {
            case "a platform role": SetupRole(applicationId: null, isActive: true, codes: ["users:read"]); break;
            case "another application's role": SetupRole(Guid.NewGuid(), isActive: true, codes: ["crm:contacts:read"]); break;
            case "an inactive role": SetupRole(_application.Id, isActive: false, codes: ["shop:orders:read"]); break;
            case "a role without permissions": SetupRole(_application.Id, isActive: true, codes: []); break;
            case "a deleted role":
                _roles.Setup(r => r.GetByIdAsync(_roleId, It.IsAny<CancellationToken>()))
                    .ReturnsAsync((Auth.Domain.Entities.Role?)null);
                break;
        }

        await Enter();

        VerifyNothingWritten();
        _log.Entries.Where(entry => entry.Level == LogLevel.Warning).Should().ContainSingle()
            .Which.Values.Should().Contain([_roleId.ToString(), _application.Id.ToString(), _userId.ToString()]);
    }

    [Fact]
    public async Task ARoleRepairedAfterBeingSkipped_IsGivenAtTheNextEntry()
    {
        SetupRole(_application.Id, isActive: false, codes: ["shop:orders:read"]);
        await Enter();
        VerifyNothingWritten();

        SetupRole(_application.Id, isActive: true, codes: ["shop:orders:read"]);
        await Enter();

        _grants.Verify(r => r.GrantOnceAsync(_application.Id, _userId, _roleId, WellKnownUserIds.System, It.IsAny<CancellationToken>()), Times.Once);
        _assigned.Should().ContainSingle();
    }

    // ===== Never breaks an entry =====

    [Fact]
    public async Task AFaultingWrite_IsLogged_AndTheEntryGoesOn()
    {
        _grants.Setup(r => r.GrantOnceAsync(_application.Id, _userId, _roleId, WellKnownUserIds.System, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the database is gone"));

        var enter = () => Enter();

        await enter.Should().NotThrowAsync();
        _assigned.Should().BeEmpty();
        _log.Entries.Where(entry => entry.Level == LogLevel.Error).Should().ContainSingle()
            .Which.Exception.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task AFaultingGrantRowRead_IsLogged_AndTheEntryGoesOn()
    {
        _grants.Setup(r => r.ExistsAsync(_application.Id, _userId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());

        var enter = () => Enter();

        await enter.Should().NotThrowAsync();
        VerifyNothingWritten();
        _log.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Error);
    }

    [Fact]
    public async Task AFaultingAudit_AfterTheRoleIsSaved_IsLogged_AndTheEntryGoesOn()
    {
        // The role.assigned audit handler does not catch; the grant guards its own publish.
        _publisher
            .Setup(p => p.Publish(It.IsAny<RoleAssignedEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("audit store down"));

        var enter = () => Enter();

        await enter.Should().NotThrowAsync();
        _grants.Verify(r => r.GrantOnceAsync(_application.Id, _userId, _roleId, WellKnownUserIds.System, It.IsAny<CancellationToken>()), Times.Once);
        _log.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Error && entry.Message.Contains("was given"));
    }

    [Fact]
    public async Task TheCallersCancellation_Propagates()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _grants.Setup(r => r.ExistsAsync(_application.Id, _userId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cancelled.Token));

        var enter = () => Enter(cancelled.Token);

        await enter.Should().ThrowAsync<OperationCanceledException>();
        _log.Entries.Should().NotContain(entry => entry.Level == LogLevel.Error);
    }
}
