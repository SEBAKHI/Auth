using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Application.DTOs;
using Auth.Application.Features.Applications.GetPublicBranding;
using Auth.Application.Features.Applications.UpdateApplicationLoginPanel;
using Auth.Domain.Constants;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Infrastructure.Persistence;
using Auth_API.Authorization;
using Auth_API.Common.HealthChecks;
using Auth_API.Modules.ApplicationManagement.Contracts;
using Auth_API.Modules.ApplicationManagement.Controllers;
using Auth_API.Modules.AuditLog.EventHandlers;
using Auth_API.Tests.ApplicationManagement.Commands;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ApplicationEntity = Auth.Domain.Entities.Application;
using AuditLogEntity = Auth.Domain.Entities.AuditLog;

namespace Auth_API.Tests.ApplicationManagement;

/// <summary>
/// The panel beside an application's sign-in form (OI-348 part A): one switch per application, on
/// by default, and, for the pages without a panel, whether the platform's logo stands on them.
/// Which design shows is decided elsewhere, and tested in <c>LoginDesignTests</c>.
/// </summary>
/// <remarks>
/// Deliberate breaks, each turning tests here red: start either value at false (the defaults);
/// drop the short-cut of <c>SetLoginPanel</c> (an unchanged save writes and publishes); publish
/// before the save; leave one of the nine column lists of <c>ApplicationRepository</c> without a
/// column (T2); write either value from <c>UpdateAsync</c>; leave one of the four values out of
/// the audit row; lower or remove the endpoint's permission; swap the two values in the
/// controller; drop <c>[Id] = @Id</c> from the statement; read a field left out as shown.
/// </remarks>
public class ApplicationLoginPanelTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    // --- the entity ---

    [Fact]
    public void AnApplication_StartsWithThePanelAndThePlatformsLogoShown()
    {
        var application = TestHelpers.CreateApplication(code: "CRM");

        application.LoginPanelShown.Should().BeTrue("an application keeps what it shows until somebody changes it");
        application.LoginPlatformLogoShown.Should().BeTrue();
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void AChangeOfEitherValue_IsStoredAndStamped(bool shown, bool platformLogoShown)
    {
        var application = TestHelpers.CreateApplication(code: "CRM");

        application.SetLoginPanel(shown, platformLogoShown, Admin).Should().BeTrue();

        application.LoginPanelShown.Should().Be(shown);
        application.LoginPlatformLogoShown.Should().Be(platformLogoShown);
        application.ModifiedBy.Should().Be(Admin);
    }

    [Fact]
    public void TheSameValues_ChangeNothing()
    {
        var application = TestHelpers.CreateApplication(code: "CRM");

        application.SetLoginPanel(shown: true, platformLogoShown: true, Admin).Should().BeFalse();

        application.ModifiedBy.Should().NotBe(Admin);
    }

    [Fact]
    public void TheLogosChoice_IsKeptWhileThePanelIsShown()
    {
        var application = TestHelpers.CreateApplication(code: "CRM");
        application.SetLoginPanel(shown: false, platformLogoShown: false, Admin);

        application.SetLoginPanel(shown: true, platformLogoShown: false, Admin);

        application.LoginPlatformLogoShown.Should().BeFalse("hiding the panel again brings the page back as it was");
    }

    [Theory]
    [InlineData(null, false, false, false)]
    [InlineData(true, null, true, true)]
    public void AValueLeftOut_StaysAsItIs(bool? shown, bool? platformLogoShown, bool shownAfter, bool platformLogoAfter)
    {
        var application = TestHelpers.CreateApplication(code: "CRM");
        application.LoadLoginPanel(shown: false, platformLogoShown: true);

        application.SetLoginPanel(shown, platformLogoShown, Admin).Should().BeTrue();

        application.LoginPanelShown.Should().Be(shownAfter);
        application.LoginPlatformLogoShown.Should().Be(platformLogoAfter);
    }

    // --- the handler ---

    private sealed class Harness
    {
        public Mock<IApplicationRepository> Repository { get; } = new();
        public Mock<IPublisher> Publisher { get; } = new();
        public List<ApplicationLoginPanelChangedEvent> Published { get; } = [];
        public List<string> Order { get; } = [];
        public ApplicationEntity Application { get; } = TestHelpers.CreateApplication(code: "CRM");

        public Harness(bool shown = true, bool platformLogoShown = true, bool stillThere = true)
        {
            Application.LoadLoginPanel(shown, platformLogoShown);
            Repository.Setup(r => r.GetByIdAsync(Application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Application);
            Repository.Setup(r => r.UpdateLoginPanelAsync(It.IsAny<ApplicationEntity>(), It.IsAny<CancellationToken>()))
                .Callback(() => Order.Add("save"))
                .ReturnsAsync(stillThere);
            Publisher.Setup(p => p.Publish(It.IsAny<ApplicationLoginPanelChangedEvent>(), It.IsAny<CancellationToken>()))
                .Callback((ApplicationLoginPanelChangedEvent e, CancellationToken token) =>
                {
                    Published.Add(e);
                    Order.Add(token.CanBeCanceled ? "publish:cancellable" : "publish");
                })
                .Returns(Task.CompletedTask);
        }

        public async Task<ErrorOr<ApplicationLoginPanelDto>> Save(bool? shown, bool? platformLogoShown, Guid? id = null)
        {
            // A token that can be cancelled, as a request's is: the publish must not take it.
            using var request = new CancellationTokenSource();
            return await new UpdateApplicationLoginPanelCommandHandler(
                    Repository.Object,
                    Publisher.Object,
                    TimeProvider.System,
                    NullLogger<UpdateApplicationLoginPanelCommandHandler>.Instance)
                .Handle(
                    new UpdateApplicationLoginPanelCommand(id ?? Application.Id, shown, platformLogoShown) { ChangedBy = Admin },
                    request.Token);
        }
    }

    [Fact]
    public async Task ASave_IsStoredOnItsOwn_ThenAnnouncedOnce_WithBothValuesBeforeAndAfter()
    {
        var harness = new Harness();

        var result = await harness.Save(shown: false, platformLogoShown: false);

        result.IsError.Should().BeFalse();
        result.Value.LoginPanelShown.Should().BeFalse();
        result.Value.LoginPlatformLogoShown.Should().BeFalse();
        harness.Order.Should().Equal("save", "publish");
        var published = harness.Published.Should().ContainSingle().Subject;
        published.EventId.Should().NotBeEmpty();
        published.ApplicationId.Should().Be(harness.Application.Id);
        published.ApplicationCode.Should().Be("CRM");
        (published.ShownBefore, published.ShownAfter).Should().Be((true, false));
        (published.PlatformLogoShownBefore, published.PlatformLogoShownAfter).Should().Be((true, false));
        published.TriggeredBy.Should().Be(Admin);
        harness.Repository.Verify(r => r.UpdateAsync(It.IsAny<ApplicationEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnUnchangedSave_WritesAndAnnouncesNothing()
    {
        var harness = new Harness(shown: false, platformLogoShown: false);

        var result = await harness.Save(shown: false, platformLogoShown: false);

        result.Value.LoginPanelShown.Should().BeFalse();
        result.Value.LoginPlatformLogoShown.Should().BeFalse();
        harness.Order.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ASaveThatNamesNeitherValue_WritesAndAnnouncesNothing(bool shown, bool platformLogoShown)
    {
        var harness = new Harness(shown, platformLogoShown);

        var result = await harness.Save(shown: null, platformLogoShown: null);

        result.Value.LoginPanelShown.Should().Be(shown);
        result.Value.LoginPlatformLogoShown.Should().Be(platformLogoShown);
        harness.Order.Should().BeEmpty("no row is written, so no audit row says somebody changed it");
    }

    /// <summary>
    /// Two administrators have the page open. The first hides the platform's logo; the second,
    /// whose page still shows it, switches the panel on. The first one's choice stands, and the
    /// audit row of the second names the panel alone as changed.
    /// </summary>
    [Fact]
    public async Task AnotherAdministratorsChoice_IsNotPutBack_ByAPageOpenedBeforeIt()
    {
        var harness = new Harness(shown: false, platformLogoShown: true);

        await harness.Save(shown: null, platformLogoShown: false);
        var second = await harness.Save(shown: true, platformLogoShown: null);

        second.Value.LoginPanelShown.Should().BeTrue();
        second.Value.LoginPlatformLogoShown.Should().BeFalse("the second administrator never touched it");
        harness.Published.Should().HaveCount(2);
        (harness.Published[1].ShownBefore, harness.Published[1].ShownAfter).Should().Be((false, true));
        (harness.Published[1].PlatformLogoShownBefore, harness.Published[1].PlatformLogoShownAfter).Should().Be((false, false));
    }

    [Fact]
    public async Task AnUnknownApplication_IsNotFound()
    {
        var harness = new Harness();

        var result = await harness.Save(shown: false, platformLogoShown: true, id: Guid.NewGuid());

        result.FirstError.Type.Should().Be(ErrorType.NotFound);
        harness.Order.Should().BeEmpty();
    }

    [Fact]
    public async Task AnApplicationDeletedSinceItWasRead_IsNotFound_AndNothingIsAnnounced()
    {
        var harness = new Harness(stillThere: false);

        var result = await harness.Save(shown: false, platformLogoShown: true);

        result.FirstError.Type.Should().Be(ErrorType.NotFound);
        harness.Order.Should().Equal("save");
    }

    [Fact]
    public void AnEmptyApplicationId_IsRefusedWithThePublishedCode()
    {
        new UpdateApplicationLoginPanelCommandValidator()
            .Validate(new UpdateApplicationLoginPanelCommand(Guid.Empty, true, true))
            .Errors.Select(e => e.ErrorCode).Should().Equal(ApplicationErrors.IdRequired.Code);
    }

    [Theory]
    [InlineData("""{"shown":false}""", false, null)]
    [InlineData("""{"platformLogoShown":false}""", null, false)]
    [InlineData("""{"shown":null,"platformLogoShown":true}""", null, true)]
    [InlineData("""{"shown":false,"platformLogoShown":false}""", false, false)]
    [InlineData("{}", null, null)]
    public void AFieldLeftOutOfTheRequest_OrNull_IsNotAValue(string body, bool? shown, bool? platformLogoShown)
    {
        var request = JsonSerializer.Deserialize<UpdateApplicationLoginPanelRequest>(body, JsonSerializerOptions.Web)!;

        request.Shown.Should().Be(shown);
        request.PlatformLogoShown.Should().Be(platformLogoShown);
    }

    // --- the endpoint ---

    [Fact]
    public void TheEndpoint_IsForWhoeverMayEditTheApplication()
    {
        var method = typeof(ApplicationsController).GetMethod(nameof(ApplicationsController.UpdateApplicationLoginPanel))!;

        method.GetCustomAttribute<HttpPutAttribute>()!.Template.Should().Be("{id:guid}/login-panel");
        method.GetCustomAttribute<RequirePermissionAttribute>()!.Permission
            .Should().Be(PermissionCodes.Applications.Update);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(null, false)]
    [InlineData(false, null)]
    public async Task TheEndpoint_HandsEachValueToTheCommandInItsOwnPlace(bool? shown, bool? platformLogoShown)
    {
        var sender = new Mock<ISender>();
        UpdateApplicationLoginPanelCommand? sent = null;
        sender
            .Setup(s => s.Send(It.IsAny<UpdateApplicationLoginPanelCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<ApplicationLoginPanelDto>>, CancellationToken>(
                (command, _) => sent = (UpdateApplicationLoginPanelCommand)command)
            .ReturnsAsync((ErrorOr<ApplicationLoginPanelDto>)new ApplicationLoginPanelDto());
        var controller = new ApplicationsController(sender.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var id = Guid.NewGuid();

        await controller.UpdateApplicationLoginPanel(
            id, new UpdateApplicationLoginPanelRequest(Shown: shown, PlatformLogoShown: platformLogoShown), CancellationToken.None);

        sent!.ApplicationId.Should().Be(id);
        sent.Shown.Should().Be(shown);
        sent.PlatformLogoShown.Should().Be(platformLogoShown);
    }

    // --- the anonymous answer ---

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ThePublicBranding_CarriesBothValues(bool shown, bool platformLogoShown)
    {
        var application = TestHelpers.CreateApplication(code: "CRM", name: "Acme CRM");
        application.LoadLoginPanel(shown, platformLogoShown);
        var repository = new Mock<IApplicationRepository>();
        repository.Setup(r => r.GetByCodeAsync("CRM", It.IsAny<CancellationToken>())).ReturnsAsync(application);

        var result = await new GetPublicBrandingQueryHandler(
                repository.Object, ApplicationTestImages.Composer(), LoginDesignDoubles.NoneActive())
            .Handle(new GetPublicBrandingQuery("CRM"), CancellationToken.None);

        result.Value.LoginPanelShown.Should().Be(shown);
        result.Value.LoginPlatformLogoShown.Should().Be(platformLogoShown);
        result.Value.Name.Should().Be("Acme CRM", "the application's own name and logo have no switch");
    }

    [Fact]
    public void EveryAnswerThatCarriesAnApplication_CarriesBothValues()
    {
        // The console's answers are filled by hand: one that forgets a value says "hidden".
        var builders = Directory
            .GetFiles(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth.Application"), "*.cs", SearchOption.AllDirectories)
            .Select(File.ReadAllText)
            .Where(source => source.Contains("new ApplicationDto"))
            .ToList();

        builders.Should().HaveCountGreaterThan(3, "create, update, one and the list");
        builders.Should().OnlyContain(source => Regex.IsMatch(source, @"\bLoginPanelShown = \w+\.LoginPanelShown,"));
        builders.Should().OnlyContain(source => Regex.IsMatch(source, @"\bLoginPlatformLogoShown = \w+\.LoginPlatformLogoShown,"));
    }

    // --- the audit row ---

    [Fact]
    public async Task TheAuditRow_RecordsWho_WhichApplication_AndBothValuesBeforeAndAfter()
    {
        var repository = new Mock<IAuditLogRepository>();
        var written = new List<AuditLogEntity>();
        repository.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()))
            .Callback((AuditLogEntity log, CancellationToken _) => written.Add(log))
            .Returns(Task.CompletedTask);
        var notification = new ApplicationLoginPanelChangedEvent(
            Guid.NewGuid(), Guid.NewGuid(), "CRM",
            ShownBefore: true, ShownAfter: false, PlatformLogoShownBefore: true, PlatformLogoShownAfter: false,
            Admin, DateTimeOffset.UtcNow);

        await new ApplicationLoginPanelChangedAuditEventHandler(
                repository.Object, NullLogger<ApplicationLoginPanelChangedAuditEventHandler>.Instance)
            .Handle(notification, CancellationToken.None);

        var row = written.Should().ContainSingle().Subject;
        row.Action.Should().Be("application.login_panel.changed");
        row.ActionType.Should().Be(AuditActionTypes.Application);
        AuditActions.ByCode[row.Action].Should().Be(row.ActionType);
        row.PerformedBy.Should().Be(Admin);
        row.EntityId.Should().Be(notification.ApplicationId);
        row.ApplicationId.Should().Be(notification.ApplicationId);
        row.OldValues.Should().Be("""{"loginPanelShown":true,"loginPlatformLogoShown":true}""");
        row.NewValues.Should().Be("""{"loginPanelShown":false,"loginPlatformLogoShown":false}""");
        row.AdditionalData.Should().Be("""{"applicationCode":"CRM"}""");
    }

    [Fact]
    public async Task AFailedAuditWrite_IsLoggedAndNeverReachesTheSave()
    {
        var repository = new Mock<IAuditLogRepository>();
        repository.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database down"));
        var logger = new Mock<ILogger<ApplicationLoginPanelChangedAuditEventHandler>>();

        var act = () => new ApplicationLoginPanelChangedAuditEventHandler(repository.Object, logger.Object)
            .Handle(
                new ApplicationLoginPanelChangedEvent(
                    Guid.NewGuid(), Guid.NewGuid(), "CRM", true, false, true, true, Admin, DateTimeOffset.UtcNow),
                CancellationToken.None);

        await act.Should().NotThrowAsync();
        logger.Verify(
            l => l.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    // --- the schema and the statements ---

    private static string TableSource() =>
        File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables", "Core", "Applications.sql"));

    private static string RepositorySource() =>
        File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth.Infrastructure", "Persistence", "ApplicationRepository.cs"));

    [Fact]
    public void TheTwoColumns_AreAppended_NotNull_EachWithANamedDefaultOfShown()
    {
        var columns = OrganizationCreationSchemaTests.DeclaredColumns(TableSource());

        columns.Should().HaveCountGreaterThan(3);
        columns.Select(c => c.Name).TakeLast(4).Should().Equal(
            ["DefaultMemberRoleId", "LoginPanelShown", "LoginPlatformLogoShown", "FaviconUrl"],
            "they are appended, so the publish does not rebuild the table");
        foreach (var column in columns.TakeLast(3).Take(2))
        {
            column.Definition.Should().MatchRegex(
                $@"^BIT\s+NOT NULL\s+CONSTRAINT \[DF_Applications_{column.Name}\] DEFAULT \(1\)$",
                "every application that exists keeps what it shows, and a later publish can name the constraint");
        }
    }

    [Theory]
    [InlineData("LoginPanelShown")]
    [InlineData("LoginPlatformLogoShown")]
    public void Readiness_NamesEachColumn(string column)
    {
        DatabaseReadinessHealthCheck.SchemaExpectations.Should().ContainSingle(expectation =>
            expectation.Name == $"Applications.{column} column"
            && expectation.Sql.Contains($"COL_LENGTH('dbo.Applications', '{column}') IS NOT NULL"),
            "every application read selects it, so an API ahead of its DACPAC fails every sign-in");
    }

    /// <summary>
    /// T2: a read that leaves a column out answers its default without an error, so the page of a
    /// caller that reads through it keeps its panel. Every list of an application's columns is
    /// found by its first setting, and each must name both.
    /// </summary>
    [Theory]
    [InlineData("LoginPanelShown")]
    [InlineData("LoginPlatformLogoShown")]
    public void EveryListOfTheApplicationsColumns_NamesTheColumn(string column)
    {
        var lists = RepositorySource().Split('\n')
            .Where(line => line.Contains("[SessionTimeoutMinutes], [MaxConcurrentSessions],"))
            .ToList();

        lists.Should().HaveCount(8, "seven reads and the insert");
        lists.Should().OnlyContain(line => line.Contains($"[{column}]"));
        RepositorySource().Split('\n')
            .Where(line => line.Contains("@SessionTimeoutMinutes, @MaxConcurrentSessions,"))
            .Should().ContainSingle().Which.Should().Contain($"@{column}", "the insert stores what it names");
    }

    [Theory]
    [InlineData("LoginPanelShown")]
    [InlineData("LoginPlatformLogoShown")]
    public void OnlyTheDedicatedStatement_WritesTheColumn(string column)
    {
        Regex.Matches(RepositorySource(), $@"\[{column}\] = @{column}").Should().ContainSingle(
            "a full save built from a stale copy must never put back an older choice");
        RepositorySource().Should().Contain("entity.LoadLoginPanel(LoginPanelShown, LoginPlatformLogoShown);");
    }

    /// <summary>
    /// The statement as it is sent. Without its <c>[Id]</c> one save would change every application;
    /// with the two values swapped the logo's choice would hide the panel.
    /// </summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task TheDedicatedStatement_WritesTheseColumnsOfThisApplicationOnly(bool shown, bool platformLogoShown)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var application = TestHelpers.CreateApplication(code: "CRM");
        application.SetLoginPanel(shown, platformLogoShown, Admin);

        var written = await new ApplicationRepository(db).UpdateLoginPanelAsync(application, CancellationToken.None);

        written.Should().BeTrue();
        var update = db.Commands.Should().ContainSingle().Subject;
        Regex.Replace(update.CommandText, @"\s+", " ").Trim().Should().Be(
            "UPDATE [dbo].[Applications] SET "
            + "[LoginPanelShown] = @LoginPanelShown, "
            + "[LoginPlatformLogoShown] = @LoginPlatformLogoShown, "
            + "[ModifiedAt] = @ModifiedAt, "
            + "[ModifiedBy] = @ModifiedBy "
            + "WHERE [Id] = @Id AND [IsDeleted] = 0");
        update.Parameters["Id"].Should().Be(application.Id);
        update.Parameters["LoginPanelShown"].Should().Be(shown);
        update.Parameters["LoginPlatformLogoShown"].Should().Be(platformLogoShown);
        update.Parameters["ModifiedBy"].Should().Be(Admin);
    }

    [Fact]
    public async Task TheDedicatedStatement_ReportsAGoneApplication()
    {
        var application = TestHelpers.CreateApplication(code: "CRM");
        application.SetLoginPanel(shown: false, platformLogoShown: true, Admin);

        (await new ApplicationRepository(new RecordingDbConnectionFactory(affectedRows: 0))
            .UpdateLoginPanelAsync(application, CancellationToken.None)).Should().BeFalse();
    }
}
