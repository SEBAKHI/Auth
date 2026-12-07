using System.Reflection;
using System.Text.Json;
using Auth.Application.Features.Applications.DelegationActors;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Authorization;
using Auth_API.Modules.ApplicationManagement.Controllers;
using Auth_API.Modules.AuditLog.EventHandlers;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.ApplicationManagement.Delegation;

/// <summary>
/// OI-293 Part 2: the delegated-access endpoints' authorization, routes and answers, read as the
/// pipeline reads them, and the two audit handlers.
/// </summary>
public class ApplicationDelegationActorsControllerTests
{
    private static MethodInfo Action(string name) =>
        typeof(ApplicationDelegationActorsController).GetMethod(name)
        ?? throw new InvalidOperationException($"{name} not found");

    [Theory]
    [InlineData(nameof(ApplicationDelegationActorsController.GetDelegationActors), PermissionCodes.Applications.Read)]
    [InlineData(nameof(ApplicationDelegationActorsController.OpenDelegation), PermissionCodes.Applications.Update)]
    [InlineData(nameof(ApplicationDelegationActorsController.CloseDelegation), PermissionCodes.Applications.Update)]
    [InlineData(nameof(ApplicationDelegationActorsController.SetRequestLimit), PermissionCodes.Applications.Update)]
    public void EachAction_DemandsItsApplicationPermission(string action, string permission)
    {
        Action(action).GetCustomAttributes<RequirePermissionAttribute>()
            .Select(attribute => attribute.Permission).Should().Equal(permission);
    }

    [Fact]
    public void EveryPublicAction_IsCovered_AndTheControllerNeedsAPlatformUser()
    {
        typeof(ApplicationDelegationActorsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(method => method.Name)
            .Should().BeEquivalentTo(
                nameof(ApplicationDelegationActorsController.GetDelegationActors),
                nameof(ApplicationDelegationActorsController.OpenDelegation),
                nameof(ApplicationDelegationActorsController.CloseDelegation),
                nameof(ApplicationDelegationActorsController.SetRequestLimit));

        var authorize = typeof(ApplicationDelegationActorsController).GetCustomAttribute<AuthorizeAttribute>();
        authorize.Should().NotBeNull();
        authorize!.AuthenticationSchemes.Should().BeNull("the default, platform, scheme");
        typeof(ApplicationDelegationActorsController).GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
    }

    [Fact]
    public void TheRoutes_AreUnderTheApplication()
    {
        typeof(ApplicationDelegationActorsController).GetCustomAttribute<RouteAttribute>()!.Template
            .Should().Be("api/v{version:apiVersion}/applications/{applicationId:guid}/delegation-actors");
        Action(nameof(ApplicationDelegationActorsController.GetDelegationActors)).GetCustomAttribute<HttpGetAttribute>()!.Template
            .Should().BeNull();
        Action(nameof(ApplicationDelegationActorsController.OpenDelegation)).GetCustomAttribute<HttpPutAttribute>()!.Template
            .Should().Be("{actorId:guid}");
        Action(nameof(ApplicationDelegationActorsController.CloseDelegation)).GetCustomAttribute<HttpDeleteAttribute>()!.Template
            .Should().Be("{actorId:guid}");
    }

    private static ApplicationDelegationActorsController Controller(Mock<ISender> sender, Guid caller) => new(sender.Object)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                    [new System.Security.Claims.Claim("sub", caller.ToString())], "test"))
            }
        }
    };

    [Fact]
    public async Task OpenAndClose_AnswerNoContent_AndNameTheCaller()
    {
        var caller = Guid.NewGuid();
        var target = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var sender = new Mock<ISender>();
        OpenApplicationDelegationCommand? opened = null;
        CloseApplicationDelegationCommand? closed = null;
        sender.Setup(s => s.Send(It.IsAny<OpenApplicationDelegationCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<Success>>, CancellationToken>((command, _) => opened = (OpenApplicationDelegationCommand)command)
            .ReturnsAsync(Result.Success);
        sender.Setup(s => s.Send(It.IsAny<CloseApplicationDelegationCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<Success>>, CancellationToken>((command, _) => closed = (CloseApplicationDelegationCommand)command)
            .ReturnsAsync(Result.Success);
        var controller = Controller(sender, caller);

        (await controller.OpenDelegation(target, actor, CancellationToken.None)).Should().BeOfType<NoContentResult>();
        (await controller.CloseDelegation(target, actor, CancellationToken.None)).Should().BeOfType<NoContentResult>();

        opened.Should().Be(new OpenApplicationDelegationCommand(target, actor) { OpenedBy = caller });
        closed.Should().Be(new CloseApplicationDelegationCommand(target, actor) { ClosedBy = caller });
    }

    // --- the audit handlers ---

    private static (Mock<IAuditLogRepository> Repository, Func<AuditLog?> Written) Audit()
    {
        var audit = new Mock<IAuditLogRepository>();
        AuditLog? written = null;
        audit.Setup(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()))
            .Callback<AuditLog, CancellationToken>((log, _) => written = log)
            .Returns(Task.CompletedTask);
        return (audit, () => written);
    }

    [Fact]
    public async Task OpenedAuditHandler_WritesTheCatalogueAction_NamingTargetActorAndAdministrator()
    {
        var (audit, written) = Audit();
        var opened = new ApplicationDelegationOpenedEvent(
            Guid.NewGuid(), Guid.NewGuid(), "CRM", Guid.NewGuid(), "ASSIST\"}, \"x\":1", 60, Guid.NewGuid(), DateTimeOffset.UtcNow);

        await new ApplicationDelegationOpenedAuditEventHandler(audit.Object, NullLogger<ApplicationDelegationOpenedAuditEventHandler>.Instance)
            .Handle(opened, CancellationToken.None);

        var log = written()!;
        log.Action.Should().Be(AuditActions.ApplicationDelegationOpened);
        log.Action.Should().Be("application.delegation.opened");
        log.ActionType.Should().Be(AuditActionTypes.Application);
        log.ApplicationId.Should().Be(opened.TargetApplicationId);
        log.PerformedBy.Should().Be(opened.TriggeredBy);
        using var details = JsonDocument.Parse(log.AdditionalData!);
        details.RootElement.GetProperty("applicationCode").GetString().Should().Be("CRM");
        details.RootElement.GetProperty("actorApplicationId").GetGuid().Should().Be(opened.ActorApplicationId);
        details.RootElement.GetProperty("actorApplicationCode").GetString().Should().Be(opened.ActorApplicationCode, "a quote in the value cannot break the JSON");
    }

    [Fact]
    public async Task ClosedAuditHandler_WritesTheCatalogueAction_NamingTargetActorAndAdministrator()
    {
        var (audit, written) = Audit();
        var closed = new ApplicationDelegationClosedEvent(
            Guid.NewGuid(), Guid.NewGuid(), "CRM", Guid.NewGuid(), null, Guid.NewGuid(), DateTimeOffset.UtcNow);

        await new ApplicationDelegationClosedAuditEventHandler(audit.Object, NullLogger<ApplicationDelegationClosedAuditEventHandler>.Instance)
            .Handle(closed, CancellationToken.None);

        var log = written()!;
        log.Action.Should().Be("application.delegation.closed");
        log.ActionType.Should().Be(AuditActionTypes.Application);
        log.ApplicationId.Should().Be(closed.TargetApplicationId);
        log.PerformedBy.Should().Be(closed.TriggeredBy);
        JsonDocument.Parse(log.AdditionalData!).RootElement.GetProperty("actorApplicationId").GetGuid().Should().Be(closed.ActorApplicationId);
    }

    [Fact]
    public async Task BothAuditHandlers_LogAFailure_AndNeverThrow()
    {
        var audit = new Mock<IAuditLogRepository>();
        audit.Setup(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database down"));

        var open = () => new ApplicationDelegationOpenedAuditEventHandler(audit.Object, NullLogger<ApplicationDelegationOpenedAuditEventHandler>.Instance)
            .Handle(new ApplicationDelegationOpenedEvent(Guid.NewGuid(), Guid.NewGuid(), "CRM", Guid.NewGuid(), "A", 60, null, DateTimeOffset.UtcNow), CancellationToken.None);
        var close = () => new ApplicationDelegationClosedAuditEventHandler(audit.Object, NullLogger<ApplicationDelegationClosedAuditEventHandler>.Instance)
            .Handle(new ApplicationDelegationClosedEvent(Guid.NewGuid(), Guid.NewGuid(), "CRM", Guid.NewGuid(), "A", null, DateTimeOffset.UtcNow), CancellationToken.None);

        await open.Should().NotThrowAsync("the pair is already stored; the command must not fail over its audit row");
        await close.Should().NotThrowAsync();
        audit.Verify(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public void BothActions_AreInTheCatalogue_FiledUnderApplication()
    {
        AuditActions.ByCode[AuditActions.ApplicationDelegationOpened].Should().Be(AuditActionTypes.Application);
        AuditActions.ByCode[AuditActions.ApplicationDelegationClosed].Should().Be(AuditActionTypes.Application);
    }
}
