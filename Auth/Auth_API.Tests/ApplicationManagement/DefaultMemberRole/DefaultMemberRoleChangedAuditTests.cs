using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Modules.AuditLog.EventHandlers;
using Microsoft.Extensions.Logging.Abstractions;
using AuditLogEntity = Auth.Domain.Entities.AuditLog;

namespace Auth_API.Tests.ApplicationManagement.DefaultMemberRole;

/// <summary>
/// OI-293 P3, T1: a change of an application's default role for new members gets its own audit
/// line, the role before and after, against the application and the administrator. The handler
/// runs after the save has committed, so a failed write is logged and never thrown.
/// </summary>
public class DefaultMemberRoleChangedAuditTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void TheAction_IsAnApplicationAction()
    {
        AuditActions.ApplicationDefaultMemberRoleChanged.Should().Be("application.default_member_role.changed");
        AuditActions.ByCode[AuditActions.ApplicationDefaultMemberRoleChanged].Should().Be(AuditActionTypes.Application);
    }

    [Fact]
    public async Task TheHandler_WritesTheRoleBeforeAndAfter_AgainstTheApplication_WithNoUser()
    {
        var audit = new Mock<IAuditLogRepository>();
        AuditLogEntity? written = null;
        audit.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()))
            .Callback((AuditLogEntity log, CancellationToken _) => written = log)
            .Returns(Task.CompletedTask);
        var applicationId = Guid.NewGuid();
        var previous = Guid.NewGuid();
        var role = Guid.NewGuid();

        await new ApplicationDefaultMemberRoleChangedAuditEventHandler(
                audit.Object, NullLogger<ApplicationDefaultMemberRoleChangedAuditEventHandler>.Instance)
            .Handle(
                new ApplicationDefaultMemberRoleChangedEvent(Guid.NewGuid(), applicationId, "SHOP", previous, role, Admin, DateTimeOffset.UtcNow),
                CancellationToken.None);

        written.Should().NotBeNull();
        written!.Action.Should().Be(AuditActions.ApplicationDefaultMemberRoleChanged);
        written.EntityType.Should().Be("Application");
        written.EntityId.Should().Be(applicationId);
        written.UserId.Should().BeNull("the row is about the application, not a user");
        written.PerformedBy.Should().Be(Admin);
        using var data = JsonDocument.Parse(written.AdditionalData!);
        data.RootElement.GetProperty("applicationCode").GetString().Should().Be("SHOP");
        data.RootElement.GetProperty("previousDefaultMemberRoleId").GetGuid().Should().Be(previous);
        data.RootElement.GetProperty("defaultMemberRoleId").GetGuid().Should().Be(role);
    }

    [Fact]
    public async Task TheHandler_AFailedWrite_IsLoggedNeverThrown()
    {
        var audit = new Mock<IAuditLogRepository>();
        audit.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("database"));

        var act = () => new ApplicationDefaultMemberRoleChangedAuditEventHandler(
                audit.Object, NullLogger<ApplicationDefaultMemberRoleChangedAuditEventHandler>.Instance)
            .Handle(
                new ApplicationDefaultMemberRoleChangedEvent(Guid.NewGuid(), Guid.NewGuid(), "SHOP", Guid.NewGuid(), null, Admin, DateTimeOffset.UtcNow),
                CancellationToken.None);

        await act.Should().NotThrowAsync();
    }
}
