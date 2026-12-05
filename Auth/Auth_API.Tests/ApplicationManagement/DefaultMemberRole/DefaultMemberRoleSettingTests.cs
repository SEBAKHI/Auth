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
        new PermissionGrantGuard(_permissions.Object),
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
        AdminHolds("shop:orders:read");

        var result = await Handler().Handle(Update(_roleId), CancellationToken.None);

        result.IsError.Should().BeTrue("handing out a role through a setting is no way around the grant guard");
        result.FirstError.Code.Should().Be(PermissionErrors.CannotGrantHigherPermission.Code);
        VerifyNotSaved();
        _changes.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAdministratorHoldingAWildcardOverTheRole_Passes()
    {
        AdminHolds("shop:*");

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
