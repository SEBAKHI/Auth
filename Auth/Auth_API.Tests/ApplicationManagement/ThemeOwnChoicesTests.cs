using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Auth.Application.DTOs;
using Auth.Application.Features.Applications.GetPublicBranding;
using Auth.Application.Features.Applications.UpdateApplicationAppearance;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Modules.Administration.Contracts;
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
using Microsoft.Extensions.Logging.Abstractions;
using ApplicationEntity = Auth.Domain.Entities.Application;
using AuditLogEntity = Auth.Domain.Entities.AuditLog;
using ThemeJson = Auth.Infrastructure.Persistence.PlatformSettingsRepository.ThemeJson;

namespace Auth_API.Tests.ApplicationManagement;

/// <summary>
/// Which choices of an application's appearance are its own (OI-353 A): a list of names beside
/// the saved values, from the request to the stored row, the answers and the audit entry. The
/// sites put the platform's in place of the others; the server sends both and mixes nothing.
/// </summary>
/// <remarks>
/// Deliberate breaks, each turning tests here red: read no list as an empty one, or an empty one
/// as none; write the list into the platform's row; drop <c>OwnChoices</c> from the controller;
/// leave the list out of <c>SetAppearance</c>'s comparison; take null for "none" when a theme
/// comes without a list; swap <c>CardSlot</c> and <c>CardBorderSlot</c> in one place; leave the
/// list out of an <c>ApplicationDto</c> or of the public branding; add a side menu colour to the
/// names.
/// </remarks>
public class ThemeOwnChoicesTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly Guid Admin = Guid.NewGuid();

    public static TheoryData<string> EachName => [.. ThemeOwnChoices.AllNames];

    private const string ThemeBody =
        """
        {
          "base": {"preset": "stone"}, "theme": {"preset": "amber"}, "chart": {"preset": "cyan"},
          "radius": "large", "menuAccent": "bold",
          "controlSize": {"preset": "compact"}, "tableRowHeight": {"preset": "comfortable"},
          "card": {"preset": "custom", "light": "#c10001", "dark": "#c20002"},
          "cardBorder": {"preset": "custom", "light": "#c70007", "dark": "#c80008"}
        }
        """;

    private static UpdateApplicationAppearanceRequest Request(string? own) =>
        JsonSerializer.Deserialize<UpdateApplicationAppearanceRequest>(
            $$"""{"enabled": true, "theme": {{ThemeBody}}{{(own is null ? "" : $", \"ownChoices\": {own}")}}}""", Web)!;

    private static PlatformTheme Theme() => Request(null).Theme!.ToChoices().ToTheme().Value;

    private static ThemeOwnChoices Own(params string[] names) => ThemeOwnChoices.Create(names).Value;

    // --- the names ---

    [Fact]
    public void TheNames_AreTheEight_AndNeverTheSideMenuOrTheHeader()
    {
        ThemeOwnChoices.AllNames.Should().Equal(
            "base", "theme", "chart", "card", "cardBorder", "radius", "menuAccent", "heights");
    }

    [Theory]
    [InlineData("sidebar")]
    [InlineData("sidebarActive")]
    [InlineData("headerIconSize")]
    [InlineData("controlSize")]
    [InlineData("Base")]
    [InlineData("")]
    [InlineData(null)]
    public void AnUnknownName_IsRefused_ByItsOwnCode(string? name)
    {
        var refused = ThemeOwnChoices.Create(["theme", name]);

        refused.FirstError.Code.Should().Be("Application.AppearanceChoiceUnknown");
        refused.FirstError.Type.Should().Be(ErrorType.Validation);
    }

    [Fact]
    public void AList_IsTheChoicesItNames_WhateverTheOrderOrARepeat()
    {
        Own("heights", "base", "base").Should().Be(Own("base", "heights"));
        Own("heights", "base", "base").Names.Should().Equal("base", "heights");
        Own("heights", "base").GetHashCode().Should().Be(Own("base", "heights").GetHashCode());
        Own("card").Should().NotBe(Own("cardBorder"));
    }

    // --- the stored row ---

    [Fact]
    public void NoList_AndAnEmptyList_AreStoredAndReadAsTwoThings()
    {
        var without = ThemeJson.Serialize(Theme());
        var none = ThemeJson.Serialize(Theme(), Own());

        JsonNode.Parse(without)!.AsObject().ContainsKey("own").Should().BeFalse();
        none.Should().Be(without[..^1] + ",\"own\":[]}");
        ThemeJson.ReadOwn(without).Should().BeNull("a row from before the list: every choice is its own");
        ThemeJson.ReadOwn(none).Should().Be(Own(), "and none is, here");
        ThemeJson.ReadOrNull(none).Should().Be(Theme());
    }

    [Theory]
    [MemberData(nameof(EachName))]
    public void EachName_IsStoredAndReadBackAlone(string name)
    {
        var row = ThemeJson.Serialize(Theme(), Own(name));

        JsonNode.Parse(row)!["own"]!.ToJsonString().Should().Be($"[\"{name}\"]");
        ThemeJson.ReadOwn(row).Should().Be(Own(name));
    }

    [Theory]
    [InlineData("[\"card\",\"a-later-choice\",7,null,\"heights\"]", "card,heights")]
    [InlineData("[\"a-later-choice\"]", "")]
    public void AStoredNameThisBuildDoesNotKnow_IsLeftOut_AndCostsNothingElse(string stored, string left)
    {
        var row = ThemeJson.Serialize(Theme())[..^1] + $",\"own\":{stored}}}";

        ThemeJson.ReadOwn(row)!.Names.Should().Equal(left.Split(',', StringSplitOptions.RemoveEmptyEntries));
        ThemeJson.ReadOrNull(row).Should().Be(Theme());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("7")]
    [InlineData("\"card\"")]
    [InlineData("{\"card\":true}")]
    public void AStoredListThatIsNoList_ReadsAsNone_AndTheAppearanceStays(string stored)
    {
        var row = ThemeJson.Serialize(Theme())[..^1] + $",\"own\":{stored}}}";

        ThemeJson.ReadOwn(row).Should().BeNull();
        ThemeJson.ReadOrNull(row).Should().Be(Theme());
    }

    [Fact]
    public void ThePlatformsRow_NeverHoldsAList_AndIgnoresOne()
    {
        ThemeJson.Write(Theme()).Should().Be(ThemeJson.Serialize(Theme())).And.NotContain("own");
        ThemeJson.Read(ThemeJson.Serialize(Theme(), Own("card"))).Should().Be(Theme());
    }

    // --- the entity ---

    [Fact]
    public void AThemeWithoutAList_MakesEveryChoiceItsOwn_AsAnOlderConsoleMeansIt()
    {
        var application = TestHelpers.CreateApplication();
        application.LoadAppearance(PlatformTheme.Default, Own("card"), enabled: true);

        application.SetAppearance(true, Theme(), null, Admin).Value.Should().BeTrue();

        application.ThemeOwnChoices.Should().Be(ThemeOwnChoices.Every);
    }

    [Fact]
    public void WithoutATheme_TheSavedValuesAndTheSavedListStay()
    {
        var application = TestHelpers.CreateApplication();
        application.LoadAppearance(Theme(), Own("card"), enabled: true);

        application.SetAppearance(false, null, Own("radius"), Admin).Value.Should().BeTrue();

        application.Theme.Should().Be(Theme());
        application.ThemeOwnChoices.Should().Be(Own("card"));
    }

    [Fact]
    public void AListThatChangedAlone_IsAChange_AndTheSameListIsNone()
    {
        var application = TestHelpers.CreateApplication();
        application.LoadAppearance(Theme(), Own("card"), enabled: true);

        application.SetAppearance(true, Theme(), Own("card"), Admin).Value.Should().BeFalse();
        application.ModifiedBy.Should().BeNull();
        application.SetAppearance(true, Theme(), Own("cardBorder"), Admin).Value.Should().BeTrue();
        application.ThemeOwnChoices.Should().Be(Own("cardBorder"));
    }

    [Fact]
    public void AnAppearanceFromBeforeTheList_SavedAgainAsItIs_IsNoChange_AndOneLeftToThePlatformIs()
    {
        var application = TestHelpers.CreateApplication();
        application.LoadAppearance(Theme(), null, enabled: true);

        application.SetAppearance(true, Theme(), ThemeOwnChoices.Every, Admin).Value.Should().BeFalse();
        application.ThemeOwnChoices.Should().BeNull("its row is not rewritten");
        application.SetAppearance(true, Theme(), Own(), Admin).Value.Should().BeTrue();
        application.ThemeOwnChoices.Should().Be(Own());
    }

    // --- the way of each name, in and out ---

    private static async Task<UpdateApplicationAppearanceCommand> Sent(UpdateApplicationAppearanceRequest request)
    {
        UpdateApplicationAppearanceCommand? sent = null;
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<UpdateApplicationAppearanceCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<ApplicationAppearanceDto>>, CancellationToken>(
                (command, _) => sent = (UpdateApplicationAppearanceCommand)command)
            .ReturnsAsync((ErrorOr<ApplicationAppearanceDto>)new ApplicationAppearanceDto());
        var controller = new ApplicationsController(sender.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        await controller.UpdateApplicationAppearance(Guid.NewGuid(), request, CancellationToken.None);
        return sent!;
    }

    private static async Task<(ErrorOr<ApplicationAppearanceDto> Answer, ApplicationAppearanceChangedEvent? Event, string? Row)> Save(
        ApplicationEntity application, UpdateApplicationAppearanceRequest request)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var written = new ApplicationRepository(db);
        var repository = new Mock<IApplicationRepository>();
        repository.Setup(r => r.GetByIdAsync(application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(application);
        repository.Setup(r => r.UpdateAppearanceAsync(application, It.IsAny<CancellationToken>()))
            .Returns((ApplicationEntity saved, CancellationToken token) => written.UpdateAppearanceAsync(saved, token));
        ApplicationAppearanceChangedEvent? published = null;
        var publisher = new Mock<IPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<ApplicationAppearanceChangedEvent>(), It.IsAny<CancellationToken>()))
            .Callback((ApplicationAppearanceChangedEvent e, CancellationToken _) => published = e)
            .Returns(Task.CompletedTask);

        var answer = await new UpdateApplicationAppearanceCommandHandler(
                repository.Object,
                publisher.Object,
                TimeProvider.System,
                NullLogger<UpdateApplicationAppearanceCommandHandler>.Instance)
            .Handle((await Sent(request)) with { ApplicationId = application.Id }, CancellationToken.None);

        return (answer, published, db.Commands.SingleOrDefault()?.Parameters["Theme"] as string);
    }

    private static async Task<PublicBrandingDto> Branding(ApplicationEntity application)
    {
        var repository = new Mock<IApplicationRepository>();
        repository.Setup(r => r.GetByCodeAsync(application.Code, It.IsAny<CancellationToken>())).ReturnsAsync(application);
        return (await new GetPublicBrandingQueryHandler(
                repository.Object, ApplicationTestImages.Composer(), LoginDesignDoubles.NoneActive())
            .Handle(new GetPublicBrandingQuery(application.Code), CancellationToken.None)).Value;
    }

    [Theory]
    [MemberData(nameof(EachName))]
    public async Task EachName_Alone_ReachesTheRow_TheAnswer_ThePublicBranding_AndTheAudit(string name)
    {
        var application = TestHelpers.CreateApplication(code: "CRM");

        var (answer, published, row) = await Save(application, Request($"[\"{name}\"]"));

        answer.Value.OwnChoices.Should().Equal(name);
        JsonNode.Parse(row!)!["own"]!.ToJsonString().Should().Be($"[\"{name}\"]");
        ThemeJson.ReadOrNull(row).Should().Be(Theme(), "the values of every choice are stored, its own or not");
        (await Branding(application)).ThemeOwnChoices.Should().Equal(name);
        published!.Before.Own.Should().BeNull("nothing was saved");
        published.After.Own.Should().Equal(name);
    }

    [Theory]
    [InlineData("null")]
    [InlineData(null)]
    public async Task ARequestWithoutTheField_MakesEveryChoiceItsOwn(string? own)
    {
        var application = TestHelpers.CreateApplication(code: "CRM");

        var (answer, _, row) = await Save(application, Request(own));

        answer.Value.OwnChoices.Should().Equal(ThemeOwnChoices.AllNames);
        ThemeJson.ReadOwn(row).Should().Be(
            ThemeOwnChoices.Every, "named, so a choice added one day is the platform's for it too");
    }

    [Fact]
    public async Task AnEmptyList_LeavesEveryChoiceToThePlatform()
    {
        var application = TestHelpers.CreateApplication(code: "CRM");

        var (answer, _, row) = await Save(application, Request("[]"));

        answer.Value.OwnChoices.Should().NotBeNull().And.BeEmpty();
        ThemeJson.ReadOwn(row).Should().Be(Own());
        (await Branding(application)).ThemeOwnChoices.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public async Task AnUnknownNameInARequest_SavesNothing()
    {
        var application = TestHelpers.CreateApplication(code: "CRM");

        var (answer, published, row) = await Save(application, Request("[\"theme\",\"sidebar\"]"));

        answer.FirstError.Code.Should().Be("Application.AppearanceChoiceUnknown");
        application.Theme.Should().BeNull();
        published.Should().BeNull();
        row.Should().BeNull();
    }

    [Fact]
    public async Task ThePublicBranding_OfARowFromBeforeTheList_SaysSo_AndASwitchedOffOneSaysNothing()
    {
        var application = TestHelpers.CreateApplication(code: "CRM");
        application.LoadAppearance(Theme(), null, enabled: true);
        var older = await Branding(application);
        older.Theme.Should().NotBeNull();
        older.ThemeOwnChoices.Should().BeNull();

        application.LoadAppearance(Theme(), Own("card"), enabled: false);
        var off = await Branding(application);
        off.Theme.Should().BeNull();
        off.ThemeOwnChoices.Should().BeNull();
    }

    [Fact]
    public void EveryAnswerThatCarriesAnApplication_CarriesTheList()
    {
        // The console's answers are filled by hand: one that forgets the list says "every choice".
        var builders = Directory
            .GetFiles(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth.Application"), "*.cs", SearchOption.AllDirectories)
            .Select(File.ReadAllText)
            .Where(source => source.Contains("new ApplicationDto"))
            .ToList();

        builders.Should().HaveCountGreaterThan(3, "create, update, one and the list");
        builders.Should().OnlyContain(source => Regex.IsMatch(source, @"\bThemeOwnChoices = \w+\.ThemeOwnChoices\?\.Names,"));
    }

    // --- the audit entry ---

    [Fact]
    public async Task TheAuditRow_NamesTheOwnChoices_BeforeAndAfter_EveryOneForARowFromBeforeTheList()
    {
        var application = TestHelpers.CreateApplication(code: "CRM");
        application.LoadAppearance(Theme(), null, enabled: true);
        var (_, published, _) = await Save(application, Request("[\"theme\",\"cardBorder\"]"));
        AuditLogEntity? written = null;
        var repository = new Mock<IAuditLogRepository>();
        repository.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()))
            .Callback((AuditLogEntity log, CancellationToken _) => written = log)
            .Returns(Task.CompletedTask);

        await new ApplicationAppearanceChangedAuditEventHandler(
                repository.Object, NullLogger<ApplicationAppearanceChangedAuditEventHandler>.Instance)
            .Handle(published!, CancellationToken.None);

        JsonNode.Parse(written!.OldValues!)!["own"].Deserialize<string[]>().Should().Equal(ThemeOwnChoices.AllNames);
        JsonNode.Parse(written.NewValues!)!["own"].Deserialize<string[]>().Should().Equal("theme", "cardBorder");
    }
}
