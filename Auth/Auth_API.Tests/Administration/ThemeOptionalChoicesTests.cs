using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Auth.Application.DTOs;
using Auth.Application.Features.Applications.UpdateApplicationAppearance;
using Auth.Application.Features.Platform.UpdatePlatformTheme;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Modules.Administration.Contracts;
using Auth_API.Modules.Administration.Controllers;
using Auth_API.Modules.AuditLog.EventHandlers;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using AuditLogEntity = Auth.Domain.Entities.AuditLog;

namespace Auth_API.Tests.Administration;

/// <summary>
/// The choices an appearance may leave unmade (OI-348 B, OI-352): the colours of cards, of their
/// border, of the side menu and of its selected item, and the heights of a tablet and a phone. Left out they change
/// nothing; made, each lands in its own place from the request to the stored row and the answer.
/// </summary>
/// <remarks>
/// The slots are four of one type and four of another, side by side, so every test that follows
/// a value gives each slot a value no other has: two swapped anywhere on the way turn it red.
/// Deliberate breaks: swap two members in <c>ToOptional</c>, in <c>PlatformThemeDto.From</c>, in
/// <c>ThemeJson.Serialize</c> or in the audit handler; drop <c>request.ToOptional()</c> from the
/// controller; let <c>RowInForcePx</c> return the computer's row alone.
/// </remarks>
public class ThemeOptionalChoicesTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly string[] Slots =
    [
        "card", "cardBorder", "sidebar", "sidebarActive",
        "controlSizeTablet", "controlSizePhone", "tableRowHeightTablet", "tableRowHeightPhone",
    ];

    /// <summary>A request that makes every optional choice, each with a value of its own.</summary>
    private const string FullRequest =
        """
        {
          "base": {"preset": "stone"}, "theme": {"preset": "amber"}, "chart": {"preset": "cyan"},
          "radius": "default", "menuAccent": "subtle",
          "controlSize": {"preset": "default"}, "tableRowHeight": {"preset": "default"},
          "card": {"preset": "custom", "light": "#c10001", "dark": "#c20002"},
          "cardBorder": {"preset": "custom", "light": "#c70007", "dark": "#c80008"},
          "sidebar": {"preset": "custom", "light": "#c30003", "dark": "#c40004"},
          "sidebarActive": {"preset": "custom", "light": "#c50005", "dark": "#c60006"},
          "controlSizeTablet": {"preset": "custom", "px": 41},
          "controlSizePhone": {"preset": "custom", "px": 45},
          "tableRowHeightTablet": {"preset": "custom", "px": 53},
          "tableRowHeightPhone": {"preset": "custom", "px": 59}
        }
        """;

    private static UpdatePlatformThemeRequest Request(string json = FullRequest) =>
        JsonSerializer.Deserialize<UpdatePlatformThemeRequest>(json, Web)!;

    private static ErrorOr<PlatformTheme> Create(
        ThemeOptionalChoices? optional, ThemeSizeChoice? controlSize = null, ThemeSizeChoice? tableRowHeight = null) =>
        PlatformTheme.Create(
            new ThemeColorChoice("neutral"),
            new ThemeColorChoice("neutral"),
            new ThemeColorChoice("cyan"),
            "default",
            "subtle",
            controlSize ?? ThemeSizeChoice.Default,
            tableRowHeight ?? ThemeSizeChoice.Default,
            optional: optional);

    private static ThemeSizeChoice Px(int px) => new("custom", px);

    private static ThemeColorChoice Colour(string light = "#112233", string dark = "#445566") => new("custom", light, dark);

    /// <summary>The optional slots of a serialized appearance equal the request's, each by its name.</summary>
    private static void ShouldCarryEverySlot(JsonNode appearance, string because, params string[] except)
    {
        var sent = JsonNode.Parse(FullRequest)!;
        foreach (var slot in Slots.Except(except))
        {
            foreach (var (member, value) in sent[slot]!.AsObject())
            {
                (appearance[slot]?[member]?.ToJsonString()).Should().Be(value!.ToJsonString(), $"{slot}.{member} {because}");
            }
        }
    }

    // --- nothing chosen ---

    [Fact]
    public void LeftOut_TheAppearanceIsTheOneOfToday_AndIsStoredAsItIsToday()
    {
        PlatformTheme.Default.Optional.Should().Be(ThemeOptionalChoices.None);
        Create(null).Value.Should().Be(PlatformTheme.Default);
        Create(new ThemeOptionalChoices()).Value.Should().Be(PlatformTheme.Default);
        PlatformSettingsRepository.ThemeJson.Write(Create(new ThemeOptionalChoices()).Value).Should().BeNull();
        var serialized = PlatformSettingsRepository.ThemeJson.Serialize(PlatformTheme.Default);
        Slots.Should().OnlyContain(slot => !serialized.Contains($"\"{slot}\""));
    }

    [Fact]
    public void ARequestFromBeforeTheyExisted_MakesNoneOfThem()
    {
        var older = JsonNode.Parse(FullRequest)!.AsObject();
        foreach (var slot in Slots)
        {
            older.Remove(slot);
        }

        Request(older.ToJsonString()).ToOptional().Should().Be(ThemeOptionalChoices.None);
    }

    // --- the way of each value (G9) ---

    [Fact]
    public async Task EveryChoice_LandsInItsOwnPlace_FromTheRequestToTheStoredRowAndTheAnswer()
    {
        UpdatePlatformThemeCommand? sent = null;
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<UpdatePlatformThemeCommand>(), It.IsAny<CancellationToken>()))
            .Callback((IRequest<ErrorOr<PlatformSettingsDto>> command, CancellationToken _) =>
                sent = (UpdatePlatformThemeCommand)command)
            .ReturnsAsync(new PlatformSettingsDto());
        var controller = new PlatformSettingsController(sender.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) },
            },
        };

        await controller.UpdateTheme(Request(), CancellationToken.None);

        PlatformSettings? stored = null;
        var settings = new Mock<IPlatformSettingsRepository>();
        settings.Setup(r => r.UpdateThemeAsync(It.IsAny<PlatformSettings>(), It.IsAny<CancellationToken>()))
            .Callback((PlatformSettings saved, CancellationToken _) => stored = saved)
            .Returns(Task.CompletedTask);
        var users = new Mock<IUserRepository>();
        users.Setup(r => r.GetByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<User>());
        var answer = await new UpdatePlatformThemeCommandHandler(
                settings.Object,
                users.Object,
                Mock.Of<IImageUrlComposer>(),
                Mock.Of<IPublisher>(),
                NullLogger<UpdatePlatformThemeCommandHandler>.Instance)
            .Handle(sent!, CancellationToken.None);

        ShouldCarryEverySlot(JsonSerializer.SerializeToNode(answer.Value.Theme, Web)!, "in the answer");
        var row = PlatformSettingsRepository.ThemeJson.Write(stored!.Theme)!;
        ShouldCarryEverySlot(JsonNode.Parse(row)!, "in the stored row");
        PlatformSettingsRepository.ThemeJson.Read(row).Should().Be(stored.Theme, "a stored row reads back whole");
    }

    [Fact]
    public async Task TheAuditRow_RecordsEveryChoiceUnderItsName()
    {
        AuditLogEntity? written = null;
        var repository = new Mock<IAuditLogRepository>();
        repository.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()))
            .Callback((AuditLogEntity log, CancellationToken _) => written = log)
            .Returns(Task.CompletedTask);

        await new PlatformThemeUpdatedAuditEventHandler(
                repository.Object, NullLogger<PlatformThemeUpdatedAuditEventHandler>.Instance)
            .Handle(
                new PlatformThemeUpdatedEvent(
                    Guid.NewGuid(), PlatformTheme.Default, Create(Request().ToOptional()).Value, Guid.NewGuid()),
                CancellationToken.None);

        ShouldCarryEverySlot(JsonNode.Parse(written!.NewValues!)!["theme"]!, "in the audit row");
        var before = JsonNode.Parse(written.OldValues!)!["theme"]!.AsObject();
        Slots.Should().OnlyContain(slot => before.ContainsKey(slot) && before[slot] == null);
    }

    [Fact]
    public void AnApplicationsAppearance_TakesTheCardItsBorderAndTheHeights_AndNeverTheSideMenu()
    {
        var theme = Request().ToChoices().ToTheme().Value;

        theme.Optional.Sidebar.Should().BeNull();
        theme.Optional.SidebarActive.Should().BeNull();
        ShouldCarryEverySlot(
            JsonSerializer.SerializeToNode(PlatformThemeDto.From(theme), Web)!, "in the answer", "sidebar", "sidebarActive");
        ShouldCarryEverySlot(
            JsonSerializer.SerializeToNode(ThemeSnapshot.Of(theme), Web)!, "in the event", "sidebar", "sidebarActive");
        PlatformSettingsRepository.ThemeJson.ReadOrNull(PlatformSettingsRepository.ThemeJson.Serialize(theme))
            .Should().Be(theme);
    }

    // --- what is accepted ---

    [Fact]
    public void AColour_IsKeptInLowerCase()
    {
        Create(new ThemeOptionalChoices { Card = Colour("#AABBCC", "#DDEEFF") }).Value.Optional.Card
            .Should().Be(Colour("#aabbcc", "#ddeeff"));
    }

    [Theory]
    [InlineData("card")]
    [InlineData("cardBorder")]
    [InlineData("sidebar")]
    [InlineData("sidebarActive")]
    public void AColour_WithoutBothModes_OrByARegistryName_IsRefusedByItsSlot(string slot)
    {
        ThemeOptionalChoices With(ThemeColorChoice choice) => slot switch
        {
            "card" => new ThemeOptionalChoices { Card = choice },
            "cardBorder" => new ThemeOptionalChoices { CardBorder = choice },
            "sidebar" => new ThemeOptionalChoices { Sidebar = choice },
            _ => new ThemeOptionalChoices { SidebarActive = choice },
        };

        void Refused(ThemeColorChoice choice, string code)
        {
            var error = Create(With(choice)).Errors.Should().ContainSingle().Subject;
            error.Code.Should().Be(code);
            ((object[])error.Metadata!["args"])[0].Should().Be(slot);
        }

        Refused(new ThemeColorChoice("custom", "#112233"), "SystemSettings.ThemeCustomColorInvalid");
        Refused(new ThemeColorChoice("custom", null, "#112233"), "SystemSettings.ThemeCustomColorInvalid");
        Refused(Colour("red;}body{"), "SystemSettings.ThemeCustomColorInvalid");
        Refused(new ThemeColorChoice("neutral"), "SystemSettings.ThemeUnknownColor");
        Refused(new ThemeColorChoice("blue"), "SystemSettings.ThemeUnknownColor");
        Refused(new ThemeColorChoice(string.Empty), "SystemSettings.ThemeChoiceRequired");
    }

    [Theory]
    [InlineData("card", "{\"light\":\"#112233\",\"dark\":\"#445566\"}", "SystemSettings.ThemeChoiceRequired")]
    [InlineData("controlSizePhone", "{\"px\":44}", "SystemSettings.ThemeUnknownSize")]
    public void AChoiceSentWithoutItsPreset_IsRefused_NotReadAsLeftOut(string slot, string choice, string code)
    {
        var body = JsonNode.Parse(FullRequest)!.AsObject();
        body[slot] = JsonNode.Parse(choice);

        Create(Request(body.ToJsonString()).ToOptional()).Errors.Should().ContainSingle().Which.Code.Should().Be(code);
    }

    public static TheoryData<string, int, int> DeviceBounds => new()
    {
        { "controlSizeTablet", 28, 56 },
        { "controlSizePhone", 28, 56 },
        { "tableRowHeightTablet", 32, 72 },
        { "tableRowHeightPhone", 32, 72 },
    };

    private static ThemeOptionalChoices WithSize(string slot, ThemeSizeChoice size) => slot switch
    {
        "controlSizeTablet" => new ThemeOptionalChoices { ControlSizeTablet = size },
        "controlSizePhone" => new ThemeOptionalChoices { ControlSizePhone = size },
        "tableRowHeightTablet" => new ThemeOptionalChoices { TableRowHeightTablet = size },
        _ => new ThemeOptionalChoices { TableRowHeightPhone = size },
    };

    [Theory]
    [MemberData(nameof(DeviceBounds))]
    public void ADevicesHeight_KeepsTheBoundsOfItsKind(string slot, int min, int max)
    {
        foreach (var px in new[] { min - 1, max + 1 })
        {
            var error = Create(WithSize(slot, Px(px)), controlSize: Px(28)).Errors.Should().ContainSingle().Subject;
            error.Code.Should().Be("SystemSettings.ThemeCustomSizeOutOfRange");
            error.Metadata!["args"].Should().BeEquivalentTo(new object[] { slot, min, max });
        }

        Create(WithSize(slot, new ThemeSizeChoice("huge"))).FirstError.Code.Should().Be("SystemSettings.ThemeUnknownSize");
        Create(WithSize(slot, Px(max)), controlSize: Px(28)).IsError.Should().BeFalse();
    }

    // --- a row is never lower than a control, per device (G7) ---

    [Fact]
    public void ADevicesRow_LowerThanItsOwnControls_IsRefused_NamingTheDevice()
    {
        var tablet = Create(new ThemeOptionalChoices { ControlSizeTablet = Px(50), TableRowHeightTablet = Px(49) });
        var phone = Create(new ThemeOptionalChoices { ControlSizePhone = Px(48), TableRowHeightPhone = Px(47) });

        tablet.Errors.Should().ContainSingle().Which.Code.Should().Be("SystemSettings.ThemeRowHeightBelowControlHeight");
        tablet.FirstError.Metadata!["args"].Should().BeEquivalentTo(new object[] { 49, 50, "tableRowHeightTablet" });
        phone.Errors.Should().ContainSingle().Which.Code.Should().Be("SystemSettings.ThemeRowHeightBelowControlHeight");
        phone.FirstError.Metadata!["args"].Should().BeEquivalentTo(new object[] { 47, 48, "tableRowHeightPhone" });
    }

    [Fact]
    public void ADevicesRow_LowerThanTheComputersControlsItFollows_IsRefused()
    {
        var result = Create(new ThemeOptionalChoices { TableRowHeightPhone = Px(35) });

        result.Errors.Should().ContainSingle();
        result.FirstError.Metadata!["args"].Should().BeEquivalentTo(new object[] { 35, 36, "tableRowHeightPhone" });
    }

    [Fact]
    public void ATallerControlOnAPhone_BesideRowsLeftAsTheComputers_IsAccepted_AndRaisesThem()
    {
        var theme = Create(new ThemeOptionalChoices { ControlSizePhone = Px(48) }).Value;

        theme.Optional.TableRowHeightPhone.Should().BeNull("the choice itself stays unmade");
        theme.ControlHeightPhonePx.Should().Be(48);
        theme.TableRowHeightPhonePx.Should().Be(48);
        theme.TableRowHeightPx.Should().Be(44, "the computer's row is its own");
        theme.TableRowHeightTabletPx.Should().Be(44);
    }

    [Fact]
    public void ADeviceLeftUnset_FollowsTheComputer_AndAPhoneNeverTheTablet()
    {
        var theme = Create(
            new ThemeOptionalChoices { ControlSizeTablet = Px(50), TableRowHeightTablet = Px(60) },
            controlSize: Px(30),
            tableRowHeight: Px(46)).Value;

        theme.ControlHeightTabletPx.Should().Be(50);
        theme.TableRowHeightTabletPx.Should().Be(60);
        theme.ControlHeightPhonePx.Should().Be(30);
        theme.TableRowHeightPhonePx.Should().Be(46);
    }

    // --- the stored row ---

    [Fact]
    public void TheLongestRow_FitsThePlatformsColumn()
    {
        var custom = Colour("#aabbcc", "#aabbcc");
        var theme = PlatformTheme.Create(
            custom, custom, custom, "default", "subtle", Px(56), Px(56), "small",
            new ThemeOptionalChoices
            {
                Card = custom,
                CardBorder = custom,
                Sidebar = custom,
                SidebarActive = custom,
                ControlSizeTablet = Px(56),
                ControlSizePhone = Px(56),
                TableRowHeightTablet = Px(56),
                TableRowHeightPhone = Px(56),
            }).Value;

        // [PlatformSettings].[Theme] is NVARCHAR(1000): a longer row would be cut or refused.
        PlatformSettingsRepository.ThemeJson.Write(theme)!.Length.Should().BeLessThan(1000);
    }

    public static TheoryData<string, string> UnreadableStoredChoices
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var slot in Slots)
            {
                foreach (var value in new[]
                {
                    "7", "null", "[]", "\"compact\"", "{}", "{\"preset\":7}", "{\"preset\":\"a-later-name\"}",
                    "{\"preset\":\"custom\"}", "{\"preset\":\"custom\",\"light\":\"#112233\",\"px\":500}",
                })
                {
                    data.Add(slot, value);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(UnreadableStoredChoices))]
    public void AStoredChoiceThisBuildCannotRead_ReadsAsUnmade_AndCostsNothingElse(string slot, string value)
    {
        var full = Create(Request().ToOptional()).Value;
        var row = JsonNode.Parse(PlatformSettingsRepository.ThemeJson.Write(full)!)!.AsObject();
        row[slot] = JsonNode.Parse(value);

        var read = PlatformSettingsRepository.ThemeJson.Read(row.ToJsonString());

        var optional = full.Optional;
        read.Optional.Should().Be(slot switch
        {
            "card" => optional with { Card = null },
            "cardBorder" => optional with { CardBorder = null },
            "sidebar" => optional with { Sidebar = null },
            "sidebarActive" => optional with { SidebarActive = null },
            "controlSizeTablet" => optional with { ControlSizeTablet = null },
            "controlSizePhone" => optional with { ControlSizePhone = null },
            "tableRowHeightTablet" => optional with { TableRowHeightTablet = null },
            _ => optional with { TableRowHeightPhone = null },
        });
        read.ControlSize.Should().Be(full.ControlSize);
    }

    [Fact]
    public void AStoredRow_LowerThanItsDevicesControls_ReadsAsUnmade()
    {
        var row = JsonNode.Parse(PlatformSettingsRepository.ThemeJson.Serialize(PlatformTheme.Default))!.AsObject();
        row["controlSizePhone"] = JsonNode.Parse("{\"preset\":\"custom\",\"px\":50}");
        row["tableRowHeightPhone"] = JsonNode.Parse("{\"preset\":\"custom\",\"px\":40}");

        var read = PlatformSettingsRepository.ThemeJson.Read(row.ToJsonString());

        read.Optional.Should().Be(new ThemeOptionalChoices { ControlSizePhone = Px(50) });
        read.TableRowHeightPhonePx.Should().Be(50);
    }
}
