using System.Diagnostics;
using System.Text;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Infrastructure.Notifications.Finishing;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Notifications.Finishing;

/// <summary>
/// OI-342: a message as large as one may be, made of what costs most to read. What comes after the render has
/// the second a render has. Whoever sees a draft gets an answer, and a message that is sent arrives with its code.
/// </summary>
public class HeavyMessagesTests
{
    /// <summary>
    /// The slowest of these takes less than one second on its own. This is more, because the machine runs other
    /// tests at the same time, and less than any of them took before what makes it slow was limited.
    /// </summary>
    private static readonly TimeSpan MostTime = TimeSpan.FromSeconds(5);

    /// <summary>For those below that ask where an element ends: they took three to four seconds while that was looked for in all that follows.</summary>
    private static readonly TimeSpan MostTimeToFindTheEnds = TimeSpan.FromSeconds(2);

    /// <summary>Room for the layout, a code at the end, and what closes the message.</summary>
    private const int Size = NotificationLimits.MaxRenderedBytes - 200;

    private const string Value = "{{ OtpCode }}";

    /// <summary>A source can be longer than what it renders, and the names in a finding are looked up in it.</summary>
    private static readonly string LongSource = "{% comment %}" + Repeat("a.", 400_000) + "{% endcomment %}";

    /// <summary>The bodies by name. A value is as long as its marker, 28 letters.</summary>
    private static readonly Dictionary<string, Func<string>> Bodies = new()
    {
        ["an address in every attribute of one tag"] = () => "<p " + Numbered(i => $"a{i}=//x ", Size) + ">",
        ["a style in every attribute of one tag"] = () => "<p " + Repeat("style=color:url(//a) ", Size) + ">",
        ["open tags in a select"] = () => Repeat("<select>", 160) + Repeat("<a", Size - 160),
        ["open tags in a frame"] = () => "<iframe>" + Repeat("<a", Size - 8),
        ["end tags in a frame"] = () => "<iframe>" + Repeat("</a", Size - 8),
        ["titles with a tag"] = () => Repeat("<title><b</title>", Size),
        ["one mark for outlook, with spaces"] = () => "<!--[if x]>" + Repeat(" ", Size - 20) + "x-->",
        ["comments for outlook"] = () => Repeat("<!--[if mso]><i>x</i><![endif]-->", Size),
        ["bold left open, and paragraphs"] = () => "<div>" + Numbered(i => $"<b a{i}>", 3_000) + "</div>" + Repeat("<p>x</p>", Size - 3_100),
        ["the same for outlook"] = () => "<!--[if mso]><p>" + Numbered(i => $"<b a{i}>", 9_000) + Repeat("<p>x", Size - 9_100) + "<![endif]-->",
        ["links and boxes left open"] = () => Repeat("<a><div>", Size),
        ["bold in bold, then tables"] = () => Repeat("<b>", Size / 2) + Repeat("<table>", Size / 2),
        ["bold in bold, then end tags"] = () => Repeat("<b>", Size / 2) + Repeat("</a>", Size / 2),
        ["boxes in boxes"] = () => Repeat("<div>", Size / 2) + Repeat("</div>", Size / 2),
        ["svg in svg"] = () => Repeat("<svg>", Size),
        ["svg in svg, then end tags"] = () => Repeat("<svg>", Size / 2) + Repeat("</b>", Size / 2),
        ["svg one after the other"] = () => Repeat("<svg></svg>", Size),
        ["objects"] = () => Repeat("<object></object>", Size),
        ["one long word after an address"] = () => "<p>//" + Repeat("a", Size - 5),
        ["one long name of a host"] = () => "<p>" + Repeat("a.", Size / 2) + Repeat(Value + "<i></i>", Size / 2),
        ["values after spaces that may be hidden"] = () => "//<b>" + Repeat("a ", Size / 2) + "</b>" + Repeat(Value + "<i></i>", Size / 2),
        ["values and addresses"] = () => Repeat(Value + "//", Size / 2) + Repeat("// ", Size / 2),
        ["addresses after a sign"] = () => Repeat("&lt;// ", Size / 2) + Repeat(Value + " ", Size / 2) + "&gt;",
        ["quotes with an address"] = () => Repeat("\"//", Size),
        ["a style on every tag"] = () => Repeat("<p style=\"background:url(//a.b)\">", Size),
        ["style sheets"] = () => Repeat("<style>a{background:url(//a.b)}</style>", Size),
        ["one style sheet of names"] = () => "<style>//" + Repeat("a.", Size - 9),
        ["hosts that nobody wrote, beside a long source"] = () =>
            LongSource + "<p {% for i in (1..370) %}b{{ i }}=//" + Repeat("a.", 120) + "x{{ i }}." + Repeat("a.", 118) + "a {% endfor %}>",
        ["one long host that nobody wrote"] = () => LongSource + "<p b=//{% for i in (1..9) %}" + Repeat("a.", 10_000) + "{% endfor %}b>",
        ["style sheets left open"] = () => Repeat("<style>", Size),
        ["one line break, with spaces"] = () => "<br" + Repeat(" ", Size - 4),
        ["links with an address left open"] = () => Repeat("<a href=\"\"", Size),
        ["scripts left open around style sheets"] = () => Repeat("<script><style></style>", Size),
        ["titles left open for outlook, then end tags"] = () => Repeat("<!--[if x]><title><![endif]-->", Size / 2) + Repeat("</b>", Size / 2),
        ["the same with a tag in the title"] = () => Repeat("<!--[if x]><title><b<![endif]-->", Size / 2) + Repeat("</b>", Size / 2),
        ["noscript left open for outlook, then end tags"] = () => Repeat("<!--[if x]><noscript><![endif]-->", Size / 2) + Repeat("</b>", Size / 2),
        ["style sheets left open for outlook, then end tags"] = () => Repeat("<!--[if x]><style>//a.b<![endif]-->", Size / 2) + Repeat("</b>", Size / 2),
        ["signs that start nothing"] = () => Repeat("<", Size),
        ["signs in a title"] = () => "<title>" + Repeat("<b", Size - 20) + "</title>",
        ["signs in a style sheet"] = () => "<style>" + Repeat("<b", Size - 20) + "</style>",
        ["comments left open in a style sheet"] = () => "<style>" + Repeat("<!--", Size - 20) + "</style>",
        ["end tags with words"] = () => Repeat("</b x>", Size),
        ["signs in the words of tags"] = () => Repeat("<b title='<b'>", Size),
        ["one tag with many signs"] = () => "<b " + Repeat("a='<b' ", Size - 5) + ">",
    };

    /// <summary>These stand for the limits. The first has fewer elements inside each other than the limit, and the last none that nobody wrote.</summary>
    private static readonly string[] OverALimit = ["bold left open, and paragraphs", "the same for outlook", "boxes in boxes"];

    private static readonly string[] AskForTheEnds =
    [
        "titles left open for outlook, then end tags", "the same with a tag in the title",
        "noscript left open for outlook, then end tags", "style sheets left open for outlook, then end tags",
    ];

    public static TheoryData<string> Names => new(Bodies.Keys);
    public static TheoryData<string> NamesOverALimit => new(OverALimit);

    [Theory]
    [MemberData(nameof(Names))]
    public async Task AMessage_IsPreviewedAndSentInTime_WithItsCode(string name)
    {
        var body = Bodies[name]() + "<p>" + Value + "</p>";
        await new MessageKit().SendAsync("<p>" + Value + "</p>");
        var watch = Stopwatch.StartNew();

        var preview = await PreviewAsync(new MessageKit(), body);
        var previewed = watch.Elapsed;
        watch.Restart();
        var sent = await new MessageKit().SendAsync(body);
        var isSent = watch.Elapsed;
        watch.Restart();
        var asText = await new MessageKit().SendAsync("<p>" + Value + "</p>", body);
        var isSentAsText = watch.Elapsed;

        previewed.Should().BeLessThan(MostTime);
        isSent.Should().BeLessThan(MostTime);
        isSentAsText.Should().BeLessThan(MostTime);
        if (AskForTheEnds.Contains(name))
        {
            // Of the two that read the HTML, the one that nothing else on the machine held up.
            (previewed < isSent ? previewed : isSent).Should().BeLessThan(MostTimeToFindTheEnds);
        }

        if (preview.IsError)
        {
            preview.FirstError.Code.Should().BeOneOf(TemplateErrors.TooComplex.Code, NotificationErrors.UnsafeContent("en", "x", "").Code);
        }

        (sent.BodyHtml.Length > 0 ? sent.BodyHtml : sent.BodyText).Should().Contain(MessageKit.Code);
        asText.BodyText.Should().Contain(MessageKit.Code);
    }

    /// <summary>Nothing comes after the layout, so nothing closes what it leaves open at its end.</summary>
    [Theory]
    [InlineData("<a")]
    [InlineData("<a ")]
    public async Task ALayoutThatEndsInTagsLeftOpen_IsReadInTime(string tag)
    {
        await new MessageKit().SendAsync("<p>" + Value + "</p>");
        var kit = new MessageKit("<html><body>{{ content | raw }}<svg></svg><object></object>" + Repeat(tag, Size));
        var watch = Stopwatch.StartNew();

        var sent = await kit.SendAsync("<p>" + Value + "</p>");

        watch.Elapsed.Should().BeLessThan(MostTime);
        (sent.BodyHtml.Length > 0 ? sent.BodyHtml : sent.BodyText).Should().Contain(MessageKit.Code);
    }

    [Theory]
    [MemberData(nameof(NamesOverALimit))]
    public async Task OverALimit_NothingIsPublished_AndWhatIsSentGoesAsTextWithItsCode(string name)
    {
        var body = "<p>" + Value + "</p>" + Bodies[name]();
        var kit = new MessageKit();

        var sent = await kit.SendAsync(body, "Hello {{ UserName }}");

        (await new MessageKit().PublishAsync(body)).FirstError.Code.Should().Be(TemplateErrors.TooComplex.Code);
        (await new MessageKit().RollbackAsync(body)).FirstError.Code.Should().Be(TemplateErrors.TooComplex.Code);
        (await PreviewAsync(new MessageKit(), body)).FirstError.Should().Be(TemplateErrors.TooComplex);
        (await new MessageKit().PublishLayoutAsync($"<html><body>{Bodies[name]()}{{{{ content }}}}</body></html>")).FirstError.Code
            .Should().Be(TemplateErrors.TooComplex.Code);
        sent.BodyHtml.Should().BeEmpty();
        sent.BodyText.Should().Be($"Hello Jane\n{MessageKit.ResetLink}\n{MessageKit.Code}");
        var line = kit.Log.Entries.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Error);
        line.Message.Should().Contain("at too much markup, ");
    }

    /// <summary>Far more than a message somebody wrote has, and still read as it is.</summary>
    [Fact]
    public async Task UpToTheLimits_AMessageIsLeftAsItIs()
    {
        // The html and the body around it, and the p and the b in it, are inside each other as well.
        var nested = string.Concat(Enumerable.Repeat("<div>", MarkupParser.MostNested - 5));
        var closed = string.Concat(Enumerable.Repeat("</div>", MarkupParser.MostNested - 5));
        var copied = "<div><b>x</div>" + string.Concat(Enumerable.Repeat("<p>x</p>", MarkupParser.MostCopies - 10));
        var body = $"{nested}<p><b>{Value}</b></p>{closed}{copied}";

        var sent = await new MessageKit().SendAsync(body);

        sent.BodyHtml.Should().Contain($"{nested}<p><b>{MessageKit.Code}</b></p>{closed}{copied}");
        (await new MessageKit().PublishAsync(body)).IsError.Should().BeFalse();
    }

    private static Task<ErrorOr.ErrorOr<RenderedNotification>> PreviewAsync(MessageKit kit, string body) => kit.Service.RenderContentAsync(
        new NotificationContentRenderRequest
        {
            Channel = NotificationChannelType.Email,
            LanguageCode = "en",
            Subject = "Hello",
            BodyHtml = body,
            Variables = MessageKit.Values(),
        },
        CancellationToken.None);

    private static string Repeat(string part, int size) =>
        new StringBuilder().Insert(0, part, size / part.Replace(Value, new string('x', 32)).Length).ToString();

    private static string Numbered(Func<int, string> part, int size)
    {
        var text = new StringBuilder();
        for (var i = 0; text.Length < size - 20; i++)
        {
            text.Append(part(i));
        }

        return text.ToString();
    }
}
