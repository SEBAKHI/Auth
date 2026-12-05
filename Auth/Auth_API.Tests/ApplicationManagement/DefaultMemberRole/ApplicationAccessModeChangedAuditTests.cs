using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Modules.AuditLog.EventHandlers;
using Microsoft.Extensions.Logging.Abstractions;
using ApplicationEntity = Auth.Domain.Entities.Application;
using AuditLogEntity = Auth.Domain.Entities.AuditLog;

namespace Auth_API.Tests.ApplicationManagement.DefaultMemberRole;

/// <summary>
/// OI-293 P3, review F1: opening an application to everyone is what starts handing out its
/// default role for members, so every change of the access mode gets its own audit line naming
/// who made it and when, the mode before and after by name. The aggregate raises it only on a
/// change; the handler runs after the save has committed, so a failed write is logged and
/// never thrown.
/// </summary>
/// <remarks>
/// Deliberate break: drop the raise in <c>Application.Update</c>; the opening and closing
/// tests turn red.
/// </remarks>
public class ApplicationAccessModeChangedAuditTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static void Save(ApplicationEntity application, ApplicationAccessMode accessMode, Guid? by = null) =>
        application.Update(
            "SHOP", null, null, null, null, null, false, false, false, 60, 5, accessMode, by ?? Admin);

    [Fact]
    public void Opening_RaisesOneChange_FromRestrictedToEveryone_ByTheSaver()
    {
        var application = ApplicationEntity.Create("shop", "SHOP", null, null, Guid.NewGuid());
        application.AccessMode.Should().Be(ApplicationAccessMode.Restricted, "a new application starts restricted");
        application.ClearDomainEvents();

        Save(application, ApplicationAccessMode.Everyone);

        var raised = application.DomainEvents.Should().ContainSingle().Subject
            .Should().BeOfType<ApplicationAccessModeChangedEvent>().Subject;
        raised.ApplicationId.Should().Be(application.Id);
        raised.ApplicationCode.Should().Be("SHOP");
        raised.PreviousAccessMode.Should().Be(ApplicationAccessMode.Restricted);
        raised.AccessMode.Should().Be(ApplicationAccessMode.Everyone);
        raised.TriggeredBy.Should().Be(Admin);
        raised.OccurredAt.Offset.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void Closing_RaisesOneChange_FromEveryoneToRestricted()
    {
        var application = ApplicationEntity.Create("shop", "SHOP", null, null, Guid.NewGuid());
        Save(application, ApplicationAccessMode.Everyone);
        application.ClearDomainEvents();
        var closer = Guid.NewGuid();

        Save(application, ApplicationAccessMode.Restricted, closer);

        var raised = application.DomainEvents.OfType<ApplicationAccessModeChangedEvent>().Should().ContainSingle().Subject;
        raised.PreviousAccessMode.Should().Be(ApplicationAccessMode.Everyone);
        raised.AccessMode.Should().Be(ApplicationAccessMode.Restricted);
        raised.TriggeredBy.Should().Be(closer);
    }

    [Theory]
    [InlineData(ApplicationAccessMode.Restricted)]
    [InlineData(ApplicationAccessMode.Everyone)]
    public void AnUpdateKeepingTheMode_RaisesNothing(ApplicationAccessMode mode)
    {
        var application = ApplicationEntity.Create("shop", "SHOP", null, null, Guid.NewGuid());
        Save(application, mode);
        application.ClearDomainEvents();

        Save(application, mode);

        application.DomainEvents.Should().BeEmpty("a save that resends the mode it read changes nothing");
    }

    [Fact]
    public void TheAction_IsAnApplicationAction()
    {
        AuditActions.ApplicationAccessModeChanged.Should().Be("application.access_mode.changed");
        AuditActions.ByCode[AuditActions.ApplicationAccessModeChanged].Should().Be(AuditActionTypes.Application);
    }

    [Fact]
    public async Task TheHandler_WritesTheModeBeforeAndAfterByName_AgainstTheApplication_WithNoUser()
    {
        var audit = new Mock<IAuditLogRepository>();
        AuditLogEntity? written = null;
        audit.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()))
            .Callback((AuditLogEntity log, CancellationToken _) => written = log)
            .Returns(Task.CompletedTask);
        var applicationId = Guid.NewGuid();

        await new ApplicationAccessModeChangedAuditEventHandler(
                audit.Object, NullLogger<ApplicationAccessModeChangedAuditEventHandler>.Instance)
            .Handle(
                new ApplicationAccessModeChangedEvent(
                    Guid.NewGuid(), applicationId, "SHOP", ApplicationAccessMode.Restricted, ApplicationAccessMode.Everyone,
                    Admin, DateTimeOffset.UtcNow),
                CancellationToken.None);

        written.Should().NotBeNull();
        written!.Action.Should().Be(AuditActions.ApplicationAccessModeChanged);
        written.EntityType.Should().Be("Application");
        written.EntityId.Should().Be(applicationId);
        written.ApplicationId.Should().Be(applicationId);
        written.UserId.Should().BeNull("the row is about the application, not a user");
        written.PerformedBy.Should().Be(Admin);
        using var data = JsonDocument.Parse(written.AdditionalData!);
        data.RootElement.GetProperty("applicationCode").GetString().Should().Be("SHOP");
        data.RootElement.GetProperty("previousAccessMode").GetString().Should().Be("Restricted");
        data.RootElement.GetProperty("accessMode").GetString().Should().Be("Everyone");
    }

    [Fact]
    public async Task TheHandler_AFailedWrite_IsLoggedNeverThrown()
    {
        var audit = new Mock<IAuditLogRepository>();
        audit.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("database"));

        var act = () => new ApplicationAccessModeChangedAuditEventHandler(
                audit.Object, NullLogger<ApplicationAccessModeChangedAuditEventHandler>.Instance)
            .Handle(
                new ApplicationAccessModeChangedEvent(
                    Guid.NewGuid(), Guid.NewGuid(), "SHOP", ApplicationAccessMode.Everyone, ApplicationAccessMode.Restricted,
                    Admin, DateTimeOffset.UtcNow),
                CancellationToken.None);

        await act.Should().NotThrowAsync();
    }
}
