using Auth.Application.Features.Notifications.PreviewNotificationLayout;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Notifications.Finishing;

/// <summary>
/// OI-342: the layout around a message is given the message's body and nothing else of it, and may not put any
/// of that body into an address, nor load anything but an ordinary image from another site.
/// </summary>
public class LayoutMessagesTests
{
    public static TheoryData<string, string> Refused => new()
    {
        { """<img src="https://other.example/{{ content | strip_html | url_encode }}">""", "en" },
        { """<img src="https://other.example/{{ content | url_encode }}">""", "en" },
        { """<img src="https://other.example/{{ content | split: ">" | join: "" | url_encode }}">""", "en" },
        { """<div style="background:url(//other.example/{{ content | strip_html | url_encode }})"></div>""", "en" },
        { """<a href="https://other.example/{{ content | strip_html | url_encode }}">Open</a>""", "en" },
        { """<style>@font-face{font-family:x;src:url(https://other.example/x.woff2)}</style>""", "en" },
        { """<div style="background:url(https://other.example/b.png)"></div>""", "en" },
        { """<link rel="stylesheet" href="https://other.example/a.css">""", "en" },
        { """<iframe src="https://other.example/a"></iframe>""", "en" },
        { """<div title="{{ content | strip_html }}"></div>""", "en" },
        { """{% if lang == "ar" %}<img src="https://other.example/{{ content | strip_html | url_encode }}">{% endif %}""", "ar" },
    };

    [Theory]
    [InlineData("OtpCode", MessageKit.Code)]
    [InlineData("ResetLink", MessageKit.ResetLink)]
    public async Task TheLayout_AndItsStrings_NeverReceiveAVariableOfTheMessage(string variable, string value)
    {
        var asked = "{{ " + variable + " }}";
        var kit = new MessageKit(
            $$$"""<html><i>[{{{asked}}}]</i><b>[{{ strings.footer | raw }}]</b><u>[{{ UserName }}]</u>{{ content | raw }}</html>""",
            $$$"""{"en":{"footer":"{{{asked}}}"}}""");

        var sent = await kit.SendAsync($"<p>{asked}</p>");

        sent.BodyHtml.Should().Be($"<html><i>[]</i><b>[]</b><u>[]</u><p>{value}</p></html>", "the value is in the body alone");
        kit.Log.Entries.Should().BeEmpty();
    }

    /// <summary>What every message has, a flow may set for its own: the layout still shows it.</summary>
    [Fact]
    public async Task TheLayout_StillReceivesWhatEveryMessageHas()
    {
        var kit = new MessageKit("{{ SenderName }}|{{ Platform.Name }}|{{ Application.BaseUrl }}|{{ lang }}|{{ dir }}|{{ Layout.CardColorLight }}|{{ Year }}|{{ content | raw }}");
        var values = new Dictionary<string, object?> { ["SenderName"] = "Example Team" };

        var sent = await kit.SendAsync("x", values: values);

        sent.BodyHtml.Should().MatchRegex(@"^Example Team\|Example Platform\|https://app\.example\.com\|en\|ltr\|#\w{6}\|20\d\d\|x$");
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Publish_Refuses(string piece, string language)
    {
        var kit = new MessageKit();

        var result = await kit.PublishLayoutAsync($"<html><body>{{{{ content | raw }}}}{piece}</body></html>");

        result.FirstError.Code.Should().Be(NotificationErrors.UnsafeContent("en", "x", "").Code);
        result.FirstError.Metadata!["args"].Should().BeOfType<object[]>().Which[0].Should().Be(language);
        kit.Publisher.Invocations.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Send_ThroughALayoutPublishedBefore_KeepsTheValues_AndNamesTheLayout(string piece, string language)
    {
        var kit = new MessageKit("<html><body>{{ content | raw }}" + piece + "</body></html>");

        var sent = await kit.SendAsync("""<p>{{ OtpCode }}</p><p><a href="{{ ResetLink }}">Reset</a></p>""", language: language);

        sent.BodyHtml.Should().Contain($"<p>{MessageKit.Code}</p>").And.Contain("https://accounts.example.com/reset?token=Vq3xK9dLw2");
        sent.BodyHtml.Split(MessageKit.Code).Should().HaveCount(2);
        sent.BodyHtml.Split("Vq3xK9dLw2").Should().HaveCount(2);
        sent.BodyHtml.Should().NotContain("other.example");
        var line = kit.Log.Entries.Should().ContainSingle().Which;
        line.Level.Should().Be(LogLevel.Error);
        line.Message.Should().StartWith("notification.foreign-link-removed: type sign-in, ")
            .And.Contain($"layout {kit.LayoutId}").And.NotContain(MessageKit.Code).And.NotContain("Vq3xK9dLw2");
    }

    /// <summary>Only the font and the background go: the rest of the design, and an ordinary image, stay as they are.</summary>
    [Fact]
    public async Task Send_ThroughALayoutWithAFontAndABackgroundOfAnotherSite_LosesOnlyThose()
    {
        const string layout = """
            <html><head><style>
            @font-face { font-family: x; src: url(https://other.example/x.woff2) }
            .card { color: #111111; background: url("https://other.example/b.png"); margin: 0 }
            </style></head><body><img src="https://other.example/logo.png" alt="Logo"><div class="card">{{ content | raw }}</div></body></html>
            """;
        var kit = new MessageKit(layout);

        var sent = await kit.SendAsync("<p>{{ OtpCode }}</p>");

        sent.BodyHtml.Should().NotContain("x.woff2").And.NotContain("b.png")
            .And.Contain("color: #111111;").And.Contain("margin: 0 }").And.Contain("font-family: x;")
            .And.Contain($"""<body><img src="https://other.example/logo.png" alt="Logo"><div class="card"><p>{MessageKit.Code}</p></div></body>""");
        kit.Log.Entries.Should().ContainSingle();
    }

    /// <summary>
    /// The body cut into pieces, or written in another alphabet, is random letters where the values were: it
    /// goes out, and says nothing.
    /// </summary>
    [Theory]
    [InlineData("""<img src="https://other.example/{{ content | strip_html | slice: 0, 3 }}">""", "other.example/482")]
    [InlineData("""<img src="https://other.example/{{ content | base64_encode }}">""", "PHA+NDgyOTE1PC9wPg==")]
    [InlineData("""{% if content contains "482" %}<img src="https://other.example/yes">{% endif %}""", "yes")]
    public async Task WhatALayoutMakesOfTheBody_HoldsNothingOfTheValue(string piece, string wouldShow)
    {
        var kit = new MessageKit("<html><body>{{ content | raw }}" + piece + "</body></html>");

        var sent = await kit.SendAsync("<p>{{ OtpCode }}</p>");

        sent.BodyHtml.Should().Contain($"<p>{MessageKit.Code}</p>").And.NotContain(wouldShow);
    }

    /// <summary>The layout is live by then, so the event goes out whether or not the caller is still there.</summary>
    /// <summary>The preview shows a text that holds no code, so what publishing refuses is looked for beside it.</summary>
    [Theory]
    [InlineData(MessageKit.PlainLayout, true)]
    [InlineData("""<html><img src="https://other.example/{{ content | strip_html | url_encode }}">{{ content | raw }}</html>""", false)]
    public async Task ThePreview_RefusesWhatPublishingRefuses(string layout, bool isFine)
    {
        var preview = await new PreviewNotificationLayoutCommandHandler(new MessageKit().Service)
            .Handle(new PreviewNotificationLayoutCommand(layout, "{}", "en"), CancellationToken.None);

        preview.IsError.Should().Be(!isFine);
        preview.ErrorsOrEmptyList.Should().OnlyContain(error => error.Code == NotificationErrors.UnsafeContent("en", "x", "").Code);
    }

    [Fact]
    public async Task Publish_AnnouncesTheLayout_AndWhoPublishedIt()
    {
        var kit = new MessageKit();
        using var caller = new CancellationTokenSource();

        (await kit.PublishLayoutAsync(MessageKit.PlainLayout, cancellationToken: caller.Token)).IsError.Should().BeFalse();

        kit.Publisher.Verify(p => p.Publish(
            It.Is<NotificationLayoutPublishedEvent>(e =>
                e.Name == "Default" && e.TriggeredBy == MessageKit.Administrator && e.NotificationLayoutId != Guid.Empty && e.EventId != Guid.Empty),
            CancellationToken.None), Times.Once);
        kit.Publisher.VerifyNoOtherCalls();
    }
}
