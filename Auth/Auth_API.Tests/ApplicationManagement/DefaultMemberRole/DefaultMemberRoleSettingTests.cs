using Auth.Application.Common;
using Auth.Application.Features.Applications.UpdateApplication;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Primitives;
using Auth_API.Tests.ApplicationManagement.Commands;
using Auth_API.Tests.Helpers;
using MediatR;
using Microsoft.Extensions.Logging;
using ApplicationEntity = Auth.Domain.Entities.Application;

namespace Auth_API.Tests.ApplicationManagement.DefaultMemberRole;

/// <summary>
/// OI-293 P3, T1: saving an application's default role for new members. The save is where the
/// authority of every later grant is checked, since the grant at entry has no guard of its own:
/// the role must be the application's own, active and carrying permissions, and the saving
/// administrator must hold every one of them. Null leaves the setting as it is (the logo upload
/// re-sends the body without it), the empty GUID clears it, and only a change is checked and
/// announced.
/// </summary>
/// <remarks>Deliberate break B5: drop the grant guard in the save; the amplification test turns red.</remarks>
public class DefaultMemberRoleSettingTests
{
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IRoleRepository> _roles = new();
    private readonly Mock<IPermissionRepository> _permissions = new();
    private readonly Mock<IPublisher> _publisher = new();
    private readonly List<ApplicationDefaultMemberRoleChangedEvent> _changes = [];
    private readonly List<ApplicationAccessModeChangedEvent> _modeChanges = [];
    private readonly List<string> _order = [];
    private readonly Guid _admin = Guid.NewGuid();
    private readonly ApplicationEntity _application;
    private readonly Guid _roleId = Guid.NewGuid();

    public DefaultMemberRoleSettingTests()
    {
        _application = TestHelpers.CreateApplication(code: "SHOP", accessMode: ApplicationAccessMode.Everyone);
        _applications.Setup(r => r.GetByIdAsync(_application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_application);
        _publisher
            .Setup(p => p.Publish(It.IsAny<IDomainEvent>(), It.IsAny<CancellationToken>()))
            .Callback<IDomainEvent, CancellationToken>((notification, _) =>
            {
                if (notification is ApplicationDefaultMemberRoleChangedEvent change)
                {
                    _changes.Add(change);
                }

                if (notification is ApplicationAccessModeChangedEvent modeChange)
                {
                    _order.Add("publish access mode");
                    _modeChanges.Add(modeChange);
                }
            })
            .Returns(Task.CompletedTask);

        SetupRole(_application.Id, isActive: true, codes: ["shop:orders:read", "shop:products:read"]);
        AdminHolds("*");
    }

    private void SetupRole(Guid? applicationId, bool isActive, string[] codes)
    {
        _roles.Setup(r => r.GetByIdAsync(_roleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateRole(id: _roleId, applicationId: applicationId, isActive: isActive));
        _permissions.Setup(r => r.GetRolePermissionsAsync(_roleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(codes.Select(code => TestHelpers.CreatePermission(code: code)).ToList());
    }

    private void AdminHolds(params string[] codes) =>
        _permissions.Setup(r => r.GetUserEffectivePermissionsAsync(_admin, It.IsAny<CancellationToken>()))
            .ReturnsAsync(codes);

    private UpdateApplicationCommandHandler Handler() => new(
        _applications.Object,
        new Mock<ICredentialRevocationService>().Object,
        Mock.Of<IAuthorizationCodeRepository>(),
        ApplicationTestImages.Composer(),
        new ApplicationRoleUsabilityCheck(_roles.Object, _permissions.Object),
        Held.GrantGuard(_permissions),
        ApplicationTestImages.Guard(new Mock<IUploadedImageRepository>()),
        _publisher.Object,
        new Auth.Infrastructure.MediatRDomainEventDispatcher(_publisher.Object),
        new Mock<ILogger<UpdateApplicationCommandHandler>>().Object);

    private UpdateApplicationCommand Update(Guid? roleId, string name = "SHOP") =>
        new(_application.Id, name, AccessMode: ApplicationAccessMode.Everyone, DefaultMemberRoleId: roleId)
        { ModifiedBy = _admin };

    private void VerifyNotSaved() =>
        _applications.Verify(r => r.UpdateAsync(It.IsAny<ApplicationEntity>(), It.IsAny<CancellationToken>()), Times.Never);

    private void VerifyNoRoleRead() =>
        _roles.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

    [Fact]
    public async Task AUsableRole_IsSaved_Reported_AndAnnouncedOnce()
    {
        var result = await Handler().Handle(Update(_roleId), CancellationToken.None);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        result.Value.DefaultMemberRoleId.Should().Be(_roleId);
        _applications.Verify(r => r.UpdateAsync(
            It.Is<ApplicationEntity>(a => a.DefaultMemberRoleId == _roleId),
            It.IsAny<CancellationToken>()), Times.Once);
        _changes.Should().ContainSingle().Which.Should().Match<ApplicationDefaultMemberRoleChangedEvent>(change =>
            change.ApplicationId == _application.Id
            && change.ApplicationCode == "SHOP"
            && change.PreviousRoleId == null
            && change.RoleId == _roleId
            && change.TriggeredBy == _admin);
    }

    public static TheoryData<string> UnusableRoles => new()
    {
        "a platform role", "another application's role", "an inactive role", "a role without permissions", "an unknown role",
    };

    [Fact]
    public void UnusableRoles_AreNotEmpty() => UnusableRoles.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(UnusableRoles))]
    public async Task AnUnusableRole_IsRefusedWithThePublishedCode_AndNothingIsSaved(string unusable)
    {
        var roleId = _roleId;
        switch (unusable)
        {
            case "a platform role": SetupRole(applicationId: null, isActive: true, codes: ["users:read"]); break;
            case "another application's role": SetupRole(Guid.NewGuid(), isActive: true, codes: ["crm:contacts:read"]); break;
            case "an inactive role": SetupRole(_application.Id, isActive: false, codes: ["shop:orders:read"]); break;
            case "a role without permissions": SetupRole(_application.Id, isActive: true, codes: []); break;
            case "an unknown role": roleId = Guid.NewGuid(); break;
        }

        var result = await Handler().Handle(Update(roleId), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(ApplicationErrors.DefaultMemberRoleInvalid.Code);
        result.FirstError.Type.Should().Be(ErrorOr.ErrorType.Validation);
        VerifyNotSaved();
        _changes.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAdministratorMissingOneOfTheRolesPermissions_IsRefusedByTheGrantGuard_AndNothingIsSaved()
    {
        AdminHolds("applications:update", "shop:orders:read");

        var result = await Handler().Handle(Update(_roleId), CancellationToken.None);

        result.IsError.Should().BeTrue("handing out a role through a setting is no way around the grant guard");
        result.FirstError.Code.Should().Be(PermissionErrors.CannotGrantHigherPermission.Code);
        VerifyNotSaved();
        _changes.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAdministratorHoldingAWildcardOverTheRole_Passes()
    {
        AdminHolds("applications:update", "shop:*");

        var result = await Handler().Handle(Update(_roleId), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.DefaultMemberRoleId.Should().Be(_roleId);
    }

    [Fact]
    public async Task Null_LeavesTheRoleAsItIs_AndChecksNothing_TheLogoUploadCase()
    {
        _application.LoadDefaultMemberRole(_roleId);
        AdminHolds("nothing:relevant");

        var result = await Handler().Handle(Update(null, name: "SHOP renamed"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.DefaultMemberRoleId.Should().Be(_roleId);
        VerifyNoRoleRead();
        _changes.Should().BeEmpty();
    }

    [Fact]
    public async Task ResendingTheSameRole_IsNotRecheckedOnARename_NorAnnounced()
    {
        _application.LoadDefaultMemberRole(_roleId);
        AdminHolds("nothing:relevant");

        var result = await Handler().Handle(Update(_roleId, name: "SHOP renamed"), CancellationToken.None);

        result.IsError.Should().BeFalse("an unchanged role was already checked when it was saved");
        result.Value.DefaultMemberRoleId.Should().Be(_roleId);
        VerifyNoRoleRead();
        _changes.Should().BeEmpty();
    }

    [Fact]
    public async Task TheEmptyGuid_ClearsTheRole_WithoutAnyCheck_AndIsAnnouncedOnce()
    {
        _application.LoadDefaultMemberRole(_roleId);
        AdminHolds("nothing:relevant");

        var result = await Handler().Handle(Update(Guid.Empty), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.DefaultMemberRoleId.Should().BeNull();
        VerifyNoRoleRead();
        _changes.Should().ContainSingle().Which.Should().Match<ApplicationDefaultMemberRoleChangedEvent>(change =>
            change.PreviousRoleId == _roleId && change.RoleId == null && change.TriggeredBy == _admin);
    }

    [Fact]
    public async Task ReplacingTheRole_ChecksTheNewOne_AndAnnouncesBoth()
    {
        var previous = Guid.NewGuid();
        _application.LoadDefaultMemberRole(previous);

        var result = await Handler().Handle(Update(_roleId), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _roles.Verify(r => r.GetByIdAsync(_roleId, It.IsAny<CancellationToken>()), Times.Once);
        _changes.Should().ContainSingle().Which.Should().Match<ApplicationDefaultMemberRoleChangedEvent>(change =>
            change.PreviousRoleId == previous && change.RoleId == _roleId);
    }

    [Fact]
    public async Task ARestrictedApplication_MayNameARole_ToBeGivenOnceItIsOpened()
    {
        // No new dead end: the administrator prepares the role before opening the application.
        var result = await Handler().Handle(
            new UpdateApplicationCommand(_application.Id, "SHOP", AccessMode: ApplicationAccessMode.Restricted, DefaultMemberRoleId: _roleId)
            { ModifiedBy = _admin },
            CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.DefaultMemberRoleId.Should().Be(_roleId);
        _application.DefaultMemberRoleForEntry.Should().BeNull("the role is given only while the application is open to everyone");
    }

    private void Restrict(ApplicationEntity application)
    {
        application.Update(
            application.Name, application.Description, application.BaseUrl, application.LogoUrl, application.LogoUrlDark,
            application.ContactEmail, application.AllowSelfRegistration, application.RequireTwoFactor, application.RequireEmailVerification,
            application.SessionTimeoutMinutes, application.MaxConcurrentSessions, ApplicationAccessMode.Restricted, Guid.NewGuid());
        application.ClearDomainEvents();
    }

    private UpdateApplicationCommand Open(Guid? roleId = null) =>
        new(_application.Id, "SHOP", AccessMode: ApplicationAccessMode.Everyone, DefaultMemberRoleId: roleId) { ModifiedBy = _admin };

    [Fact]
    public async Task OpeningTheApplication_ByAnAdministratorWhoCannotGrantTheStoredRole_IsRefused_AndNothingIsSaved()
    {
        // REVIEW F7: the role was named while the application was restricted, by someone who
        // could grant it. Opening it turns the role on for everyone who enters, the opener included.
        Restrict(_application);
        _application.LoadDefaultMemberRole(_roleId);
        AdminHolds("applications:update", "shop:orders:read");

        var result = await Handler().Handle(Open(), CancellationToken.None);

        result.IsError.Should().BeTrue("opening is how the role starts being given");
        result.FirstError.Code.Should().Be(PermissionErrors.CannotGrantHigherPermission.Code);
        VerifyNotSaved();
        _modeChanges.Should().BeEmpty("a refused opening opened nothing");
    }

    [Fact]
    public async Task OpeningTheApplication_ByAnAdministratorWhoCanGrantTheStoredRole_IsSaved_WithoutAnnouncingARoleChange()
    {
        Restrict(_application);
        _application.LoadDefaultMemberRole(_roleId);

        var result = await Handler().Handle(Open(), CancellationToken.None);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        _application.DefaultMemberRoleForEntry.Should().Be(_roleId);
        _permissions.Verify(r => r.GetUserEffectivePermissionsAsync(_admin, It.IsAny<CancellationToken>()), Times.Once);
        _changes.Should().BeEmpty("the role itself did not change");
    }

    [Fact]
    public async Task OpeningTheApplication_IsAudited_NamingTheOpener_AfterTheSave()
    {
        // Review F1: opening is the switch that starts the handout, so who opened it is on record.
        Restrict(_application);
        _application.LoadDefaultMemberRole(_roleId);
        _applications.Setup(r => r.UpdateAsync(It.IsAny<ApplicationEntity>(), It.IsAny<CancellationToken>()))
            .Callback(() => _order.Add("save")).Returns(Task.CompletedTask);

        var result = await Handler().Handle(Open(), CancellationToken.None);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        var opened = _modeChanges.Should().ContainSingle().Subject;
        opened.PreviousAccessMode.Should().Be(ApplicationAccessMode.Restricted);
        opened.AccessMode.Should().Be(ApplicationAccessMode.Everyone);
        opened.TriggeredBy.Should().Be(_admin);
        _order.Should().Equal("save", "publish access mode");
    }

    [Fact]
    public async Task OpeningTheApplication_WithAStoredRoleNotUsableNow_IsNotRefused_SinceItGivesNothing()
    {
        Restrict(_application);
        _application.LoadDefaultMemberRole(_roleId);
        SetupRole(_application.Id, isActive: false, codes: ["shop:orders:read"]);
        AdminHolds("nothing:relevant");

        var result = await Handler().Handle(Open(), CancellationToken.None);

        result.IsError.Should().BeFalse("no one receives a role that is not usable; repairing the role is checked by the role's own guard");
    }

    [Fact]
    public async Task OpeningTheApplication_AndNamingARole_IsCheckedOnce()
    {
        Restrict(_application);

        var result = await Handler().Handle(Open(_roleId), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _permissions.Verify(r => r.GetUserEffectivePermissionsAsync(_admin, It.IsAny<CancellationToken>()), Times.Once);
        _changes.Should().ContainSingle();
    }

    [Fact]
    public async Task AtCreation_ARoleIsRefused_BecauseNoRoleOfTheApplicationExistsYet()
    {
        var applications = new Mock<IApplicationRepository>();
        var handler = new Auth.Application.Features.Applications.CreateApplication.CreateApplicationCommandHandler(
            applications.Object, ApplicationTestImages.Composer(),
            ApplicationTestImages.Guard(new Mock<IUploadedImageRepository>()), Mock.Of<IPublisher>(),
            new Auth.Infrastructure.MediatRDomainEventDispatcher(Mock.Of<IPublisher>()),
            new Mock<ILogger<Auth.Application.Features.Applications.CreateApplication.CreateApplicationCommandHandler>>().Object);

        var result = await handler.Handle(
            new Auth.Application.Features.Applications.CreateApplication.CreateApplicationCommand("NEWAPP", "New", DefaultMemberRoleId: _roleId) { CreatedBy = _admin },
            CancellationToken.None);

        result.FirstError.Code.Should().Be(ApplicationErrors.DefaultMemberRoleInvalid.Code);
        applications.Verify(r => r.CreateAsync(It.IsAny<ApplicationEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(ApplicationAccessMode.Everyone, true)]
    [InlineData(ApplicationAccessMode.Restricted, false)]
    public void TheRoleForEntry_IsTheDefaultRole_OnlyWhileTheApplicationIsOpenToEveryone(ApplicationAccessMode mode, bool given)
    {
        var application = TestHelpers.CreateApplication(accessMode: mode);
        application.DefaultMemberRoleForEntry.Should().BeNull("no role is named yet");

        application.LoadDefaultMemberRole(_roleId);

        application.DefaultMemberRoleForEntry.Should().Be(given ? _roleId : null);
    }

    [Fact]
    public void TheAggregate_AnnouncesOnlyAChange()
    {
        var application = TestHelpers.CreateApplication();
        application.ClearDomainEvents();

        application.SetDefaultMemberRole(null, _admin);
        application.SetDefaultMemberRole(Guid.Empty, _admin);
        application.DomainEvents.Should().BeEmpty("clearing a role that is not set changes nothing");

        application.SetDefaultMemberRole(_roleId, _admin);
        application.SetDefaultMemberRole(_roleId, _admin);
        application.DomainEvents.OfType<ApplicationDefaultMemberRoleChangedEvent>().Should().ContainSingle();
        application.DefaultMemberRoleId.Should().Be(_roleId);
        application.ModifiedBy.Should().Be(_admin);
    }
}
