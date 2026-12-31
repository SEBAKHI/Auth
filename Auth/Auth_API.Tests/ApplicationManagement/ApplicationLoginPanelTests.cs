using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Application.DTOs;
using Auth.Application.Features.Applications.GetPublicBranding;
using Auth.Application.Features.Applications.UpdateApplicationLoginPanel;
using Auth.Domain.Constants;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Common.HealthChecks;
using Auth_API.Modules.ApplicationManagement.Contracts;
using Auth_API.Modules.AuditLog.EventHandlers;
using Auth_API.Tests.ApplicationManagement.Commands;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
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
/// the audit row.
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

        public async Task<ErrorOr<ApplicationLoginPanelDto>> Save(bool shown, bool platformLogoShown, Guid? id = null)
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
    [InlineData("""{"shown":false}""", false, true)]
    [InlineData("""{"platformLogoShown":false}""", true, false)]
    [InlineData("""{"shown":false,"platformLogoShown":false}""", false, false)]
    [InlineData("{}", true, true)]
    public void AFieldLeftOutOfTheRequest_ReadsAsShown(string body, bool shown, bool platformLogoShown)
    {
        JsonSerializer.Deserialize<UpdateApplicationLoginPanelRequest>(body, JsonSerializerOptions.Web)
            .Should().Be(new UpdateApplicationLoginPanelRequest(shown, platformLogoShown));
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
    public void TheTwoColumns_AreLast_NotNull_EachWithANamedDefaultOfShown()
    {
        var columns = OrganizationCreationSchemaTests.DeclaredColumns(TableSource());

        columns.Should().HaveCountGreaterThan(3);
        columns.Select(c => c.Name).TakeLast(3).Should().Equal(
            ["DefaultMemberRoleId", "LoginPanelShown", "LoginPlatformLogoShown"],
            "they are appended, so the publish does not rebuild the table");
        foreach (var column in columns.TakeLast(2))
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
}
