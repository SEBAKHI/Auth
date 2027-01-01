using Auth.Application.Common;
using Auth.Application.DTOs;
using Auth.Application.Features.Applications.CreateApplication;
using Auth.Application.Features.Applications.GetApplicationById;
using Auth.Application.Features.Applications.GetApplications;
using Auth.Application.Features.Applications.GetPublicBranding;
using Auth.Application.Features.Applications.UpdateApplication;
using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Infrastructure;
using Auth.Infrastructure.Persistence;
using Auth_API.Modules.ApplicationManagement.Contracts;
using Auth_API.Modules.ApplicationManagement.Controllers;
using Auth_API.Tests.ApplicationManagement.Commands;
using Auth_API.Tests.ErrorContract;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using ApplicationEntity = Auth.Domain.Entities.Application;

namespace Auth_API.Tests.ApplicationManagement;

/// <summary>
/// OI-353 part B, D9: an application's tab icon. An update leaves it on null (an older console
/// does not know the field) and removes it on the empty string; its image is claimed as a logo
/// is; every answer about an application carries it; the public one says only whether there is
/// one, never that the logo stands in, which the page decides.
/// </summary>
public class ApplicationFaviconTests
{
    private const string Icon = "tab.webp";
    private static readonly string ComposedIcon = $"{ApplicationTestImages.PublicBaseUrl}/{Icon}";
    private static readonly Guid Admin = Guid.NewGuid();

    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IUploadedImageRepository> _uploads = new();
    private readonly Mock<IPermissionRepository> _permissions = new();

    private ApplicationEntity Stored(string? faviconUrl = Icon)
    {
        var application = TestHelpers.CreateApplication(
            code: "CRM", name: "Acme CRM", logoUrl: "light.webp", logoUrlDark: "dark.webp", faviconUrl: faviconUrl);
        _applications.Setup(r => r.GetByIdAsync(application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(application);
        _applications.Setup(r => r.GetByCodeAsync("CRM", It.IsAny<CancellationToken>())).ReturnsAsync(application);
        return application;
    }

    private Task<ErrorOr<ApplicationDto>> Save(ApplicationEntity application, string? faviconUrl) =>
        new UpdateApplicationCommandHandler(
                _applications.Object,
                Mock.Of<ICredentialRevocationService>(),
                Mock.Of<IAuthorizationCodeRepository>(),
                ApplicationTestImages.Composer(),
                new ApplicationRoleUsabilityCheck(Mock.Of<IRoleRepository>(), _permissions.Object),
                Held.GrantGuard(_permissions),
                ApplicationTestImages.Guard(_uploads),
                Mock.Of<IPublisher>(),
                new MediatRDomainEventDispatcher(Mock.Of<IPublisher>()),
                NullLogger<UpdateApplicationCommandHandler>.Instance)
            .Handle(
                new UpdateApplicationCommand(application.Id, "Acme CRM", LogoUrl: "light.webp", FaviconUrl: faviconUrl)
                { ModifiedBy = Admin },
                CancellationToken.None);

    private Task<ErrorOr<ApplicationDto>> Create(string? faviconUrl) =>
        new CreateApplicationCommandHandler(
                _applications.Object,
                ApplicationTestImages.Composer(),
                ApplicationTestImages.Guard(_uploads),
                Mock.Of<IPublisher>(),
                new MediatRDomainEventDispatcher(Mock.Of<IPublisher>()),
                NullLogger<CreateApplicationCommandHandler>.Instance)
            .Handle(new CreateApplicationCommand("CRM", "Acme CRM", FaviconUrl: faviconUrl) { CreatedBy = Admin }, CancellationToken.None);

    [Fact]
    public async Task Update_WithoutTheIcon_LeavesIt()
    {
        var application = Stored();

        var result = await Save(application, faviconUrl: null);

        application.FaviconUrl.Should().Be(Icon, "a console that does not know the icon must not strip it by saving");
        result.Value.FaviconUrl.Should().Be(ComposedIcon);
        _uploads.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Update_WithTheEmptyString_RemovesTheIconAndKeepsBothLogos()
    {
        var application = Stored();

        var result = await Save(application, faviconUrl: "");

        application.FaviconUrl.Should().BeNull();
        result.Value.FaviconUrl.Should().BeNull();
        application.LogoUrl.Should().Be("light.webp");
        application.LogoUrlDark.Should().Be("dark.webp");
        _applications.Verify(r => r.UpdateAsync(application, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Update_WithANewUpload_StoresItsKeyAndClaimsIt()
    {
        var application = Stored(faviconUrl: null);
        _uploads.Setup(r => r.TryClaimAsync(Icon, Admin, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await Save(application, ComposedIcon);

        application.FaviconUrl.Should().Be(Icon, "the key is stored, never the address it is shown at");
        result.Value.FaviconUrl.Should().Be(ComposedIcon);
        _uploads.Verify(r => r.TryClaimAsync(Icon, Admin, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Update_WithSomeoneElsesUpload_SavesNothing()
    {
        var application = Stored(faviconUrl: null);

        var result = await Save(application, "someone-elses.webp");

        result.FirstError.Code.Should().Be(ImageErrors.NotAvailable.Code);
        _applications.Verify(
            r => r.UpdateAsync(It.IsAny<ApplicationEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(500, true)]
    [InlineData(501, false)]
    public void CreateAndUpdate_HoldTheIconToTheColumnsLength(int length, bool valid)
    {
        var icon = new string('x', length);
        string[] expected = valid ? [] : [ApplicationErrors.FaviconUrlTooLong.Code];

        new UpdateApplicationCommandValidator().Validate(
                new UpdateApplicationCommand(Guid.NewGuid(), "CRM", FaviconUrl: icon))
            .Errors.Select(e => e.ErrorCode).Should().Equal(expected);
        new CreateApplicationCommandValidator().Validate(
                new CreateApplicationCommand("CRM", "CRM", FaviconUrl: icon))
            .Errors.Select(e => e.ErrorCode).Should().Equal(expected);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(Icon, Icon)]
    public async Task Create_StoresTheIcon_AndNoneForTheEmptyString(string? sentIcon, string? stored)
    {
        ApplicationEntity? created = null;
        _applications
            .Setup(r => r.CreateAsync(It.IsAny<ApplicationEntity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ApplicationEntity application, CancellationToken _) => created = application);
        _uploads.Setup(r => r.TryClaimAsync(Icon, Admin, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await Create(sentIcon);

        created!.FaviconUrl.Should().Be(stored);
        result.Value.FaviconUrl.Should().Be(stored is null ? null : ComposedIcon);
    }

    [Fact]
    public async Task Create_WithSomeoneElsesUpload_CreatesNothing()
    {
        var result = await Create("someone-elses.webp");

        result.FirstError.Code.Should().Be(ImageErrors.NotAvailable.Code);
        _applications.Verify(
            r => r.CreateAsync(It.IsAny<ApplicationEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void TheLengthsCode_IsPublishedAs400WithThePointerToTheField()
    {
        var published = PublishedErrorCodes.All[ApplicationErrors.FaviconUrlTooLong.Code];

        published.Status.Should().Be(400);
        published.Pointer.Should().Be("#/faviconUrl");
    }

    /// <summary>The command takes it as an optional last argument: an action that stopped passing it still compiles.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(Icon)]
    public async Task TheActions_HandTheIconToTheirCommands_AbsenceAndRemovalIncluded(string? sentIcon)
    {
        var sender = new Mock<ISender>();
        UpdateApplicationCommand? sent = null;
        CreateApplicationCommand? created = null;
        sender
            .Setup(s => s.Send(It.IsAny<CreateApplicationCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<ApplicationDto>>, CancellationToken>((command, _) => created = (CreateApplicationCommand)command)
            .ReturnsAsync((ErrorOr<ApplicationDto>)new ApplicationDto { Id = Guid.NewGuid() });
        sender
            .Setup(s => s.Send(It.IsAny<UpdateApplicationCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<ApplicationDto>>, CancellationToken>((command, _) => sent = (UpdateApplicationCommand)command)
            .ReturnsAsync((ErrorOr<ApplicationDto>)new ApplicationDto { Id = Guid.NewGuid() });
        var controller = new ApplicationsController(sender.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        await controller.UpdateApplication(
            Guid.NewGuid(), new UpdateApplicationRequest("CRM", FaviconUrl: sentIcon), CancellationToken.None);

        await controller.CreateApplication(
            new CreateApplicationRequest("CRM", "CRM", FaviconUrl: sentIcon), CancellationToken.None);

        sent!.FaviconUrl.Should().Be(sentIcon);
        created!.FaviconUrl.Should().Be(sentIcon);
    }

    /// <summary>G10 on the server's side: the page decides what stands in, so a missing icon is said as missing.</summary>
    [Theory]
    [InlineData(Icon)]
    [InlineData(null)]
    public async Task ThePublicAnswer_CarriesTheIconAlone_NeverTheLogoInItsPlace(string? stored)
    {
        Stored(stored);

        var result = await new GetPublicBrandingQueryHandler(
                _applications.Object, ApplicationTestImages.Composer(), LoginDesignDoubles.NoneActive())
            .Handle(new GetPublicBrandingQuery("CRM"), CancellationToken.None);

        result.Value.FaviconUrl.Should().Be(stored is null ? null : ComposedIcon);
        result.Value.LogoUrl.Should().Be($"{ApplicationTestImages.PublicBaseUrl}/light.webp");
    }

    [Fact]
    public async Task TheConsolesAnswers_CarryTheIcon()
    {
        var application = Stored();
        _applications
            .Setup(r => r.GetPagedAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<bool?>(),
                It.IsAny<string?>(), It.IsAny<Auth.Domain.Enums.SortDirection>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(([application], 1));

        var one = await new GetApplicationByIdQueryHandler(
                _applications.Object, new Mock<IUserRepository>().Object, ApplicationTestImages.Composer(),
                NullLogger<GetApplicationByIdQueryHandler>.Instance)
            .Handle(new GetApplicationByIdQuery(application.Id), CancellationToken.None);
        var list = await new GetApplicationsQueryHandler(
                _applications.Object, new Mock<IUserRepository>().Object, ApplicationTestImages.Composer(),
                NullLogger<GetApplicationsQueryHandler>.Instance)
            .Handle(new GetApplicationsQuery(1, 10), CancellationToken.None);

        one.Value.FaviconUrl.Should().Be(ComposedIcon);
        list.Value.Applications.Should().ContainSingle().Which.FaviconUrl.Should().Be(ComposedIcon);
    }

    // --- the column ---

    [Fact]
    public void TheColumn_IsLast_Nullable_WithoutADefault()
    {
        var column = OrganizationCreationSchemaTests.DeclaredColumns(File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables", "Core", "Applications.sql")))[^1];

        column.Name.Should().Be("FaviconUrl", "it is appended, so the publish does not rebuild the table");
        column.Definition.Should().MatchRegex(@"^NVARCHAR\(500\)\s+NULL$", "as PlatformSettings.FaviconUrl");
    }

    /// <summary>A read that leaves it out answers "no icon" without an error, and a full save would then erase it.</summary>
    [Fact]
    public void EveryListOfTheApplicationsColumns_NamesIt()
    {
        var lists = File.ReadAllLines(Path.Combine(
                ApiSourceScan.SolutionDirectory(), "Auth.Infrastructure", "Persistence", "ApplicationRepository.cs"))
            .Where(line => line.Contains("[SessionTimeoutMinutes], [MaxConcurrentSessions],"))
            .ToList();

        lists.Should().HaveCount(8, "seven reads and the insert");
        lists.Should().OnlyContain(line => line.Contains("[FaviconUrl]"));
    }

    [Fact]
    public async Task TheRepository_InsertsWritesAndReadsIt()
    {
        var application = TestHelpers.CreateApplication(code: "CRM", faviconUrl: Icon);
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            rowFor: command => command.CommandText.Contains("FROM [dbo].[Applications]", StringComparison.Ordinal)
                ? new
                {
                    application.Id,
                    application.Code,
                    application.Name,
                    application.IsActive,
                    application.SessionTimeoutMinutes,
                    application.MaxConcurrentSessions,
                    AccessMode = (byte)1,
                    application.CreatedAt,
                    application.CreatedBy,
                    FaviconUrl = Icon,
                }
                : null);
        var repository = new ApplicationRepository(db);

        await repository.CreateAsync(application, CancellationToken.None);
        await repository.UpdateAsync(application, CancellationToken.None);
        var read = await repository.GetByIdAsync(application.Id, CancellationToken.None);

        var insert = db.Commands.Single(c => c.CommandText.Contains("INSERT INTO [dbo].[Applications]", StringComparison.Ordinal));
        insert.CommandText.Should().Contain("[LoginPlatformLogoShown], [FaviconUrl],")
            .And.Contain("@LoginPlatformLogoShown, @FaviconUrl,");
        insert.Parameters["FaviconUrl"].Should().Be(Icon);
        var update = db.Commands.Single(c => c.CommandText.Contains("UPDATE [dbo].[Applications] SET", StringComparison.Ordinal));
        update.CommandText.Should().MatchRegex(@"\[FaviconUrl\]\s*=\s*@FaviconUrl");
        update.Parameters["FaviconUrl"].Should().Be(Icon);
        read!.FaviconUrl.Should().Be(Icon);
    }
}
