using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Constants;
using Auth.Domain.Errors;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Notifications.Finishing;

/// <summary>
/// OI-342: what a template can and cannot do with a code or a link of the message, beyond the forms of
/// <see cref="MessageForms"/>.
/// </summary>
public class TemplateMessagesTests
{
    private const string Shown = "<p>{{ OtpCode }}</p>";

    /// <summary>
    /// A condition or a filter works on random letters that are new for every message, so whatever it makes and
    /// wherever it puts that, nothing of the value is in it.
    /// </summary>
    [Theory]
    [InlineData("""{% if OtpCode contains "4" %}<img src="https://other.example/yes">{% endif %}""", "yes")]
    [InlineData("""{% if OtpCode == "482915" %}<img src="https://other.example/yes">{% endif %}""", "yes")]
    [InlineData("""{% if OtpCode < "5" %}<img src="https://other.example/yes">{% endif %}""", "yes")]
    [InlineData("""{% case OtpCode %}{% when "482915" %}<img src="https://other.example/yes">{% endcase %}""", "yes")]
    [InlineData("""<img src="https://other.example/{{ OtpCode | slice: 0, 1 }}.png">""", "other.example/4")]
    [InlineData("""<img src="https://other.example/{{ OtpCode | slice: 0, 3 }}.png">""", "other.example/482")]
    [InlineData("""<img src="https://other.example/{{ OtpCode | base64_encode }}">""", "NDgyOTE1")]
    [InlineData("""<img src="https://other.example/{{ OtpCode | plus: 1 }}">""", "482916")]
    [InlineData("""<img src="https://other.example/{{ OtpCode | size }}">""", "other.example/6")]
    [InlineData("""<img src="https://other.example/{{ OtpCode | split: "" | join: "-" }}">""", "4-8-2-9-1-5")]
    [InlineData("""<img src="https://other.example/{{ ResetLink | split: "=" | last }}">""", "Vq3xK9dLw2")]
    [InlineData("""<img src="https://other.example/{{ ResetLink | url_encode }}">""", "Vq3xK9dLw2")]
    [InlineData("""{% assign c = OtpCode %}<img src="https://other.example/{{ c | slice: 0, 3 }}.png">""", "other.example/482")]
    [InlineData("""{% capture c %}{{ OtpCode }}{% endcapture %}<img src="https://other.example/{{ c | base64_encode }}">""", "NDgyOTE1")]
    public async Task WhatAFilterOrAConditionMakes_HoldsNothingOfTheValue(string piece, string wouldShow)
    {
        var sent = await new MessageKit().SendAsync(Shown + piece);

        sent.BodyHtml.Should().Contain(MessageKit.Code);
        string.Concat(Regex.Matches(sent.BodyHtml, "<img[^>]*>").Select(image => image.Value)).Should().NotContain(wouldShow);
        sent.BodyHtml.Should().NotContain("other.example/" + wouldShow);
    }

    /// <summary>
    /// A filter that changes the code or the link prints random letters, which nobody can type, so the template
    /// is refused, even when the message shows the value whole somewhere else, and even where nobody reads that.
    /// </summary>
    [Theory]
    [InlineData("""{% assign digits = OtpCode | split: "" %}{% for digit in digits %}<b>{{ digit }}</b>{% endfor %}""", "{{ OtpCode | split }}")]
    [InlineData("""<b>{{ OtpCode | slice: 0, 3 }}</b>""", "{{ OtpCode | slice }}")]
    [InlineData("""<b>{{ OtpCode | raw | upcase | escape }}</b>""", "{{ OtpCode | upcase }}")]
    [InlineData("""<b>{{ OtpCode | split: "" | join: "-" }}</b>""", "{{ OtpCode | split }}")]
    [InlineData("""<b>{{ "No. " | append: OtpCode | truncate: 7 }}</b>""", "{{ OtpCode | truncate }}")]
    [InlineData("""<b>{{ OtpCode.first }}</b>""", "{{ OtpCode.first }}")]
    [InlineData("""<b>{{ OtpCode[0] }}</b>""", "{{ OtpCode[...] }}")]
    [InlineData("""<a href="{{ ResetLink | replace: 'https', 'http' }}">Reset</a>""", "{{ ResetLink | replace }}")]
    [InlineData("""{% unless UserName %}{% if true %}{{ ResetLink | md5 }}{% endif %}{% endunless %}""", "{{ ResetLink | md5 }}")]
    [InlineData("{% echo OtpCode | size %}", "{{ OtpCode | size }}")]
    public async Task AFilterThatChangesAValue_IsRefused_AndTheValueArrivesAnyway(string piece, string named)
    {
        const string hidden = """<p style="display:none">{{ OtpCode }}</p>""";
        var published = await new MessageKit().PublishAsync(hidden + piece);
        var rolledBack = await new MessageKit().RollbackAsync(hidden + piece);
        var kit = new MessageKit();

        var sent = await kit.SendAsync(hidden + piece);

        published.FirstError.Metadata!["args"].Should().BeOfType<object[]>().Which.Should().Equal("en", named, "-");
        rolledBack.FirstError.Code.Should().Be(published.FirstError.Code);
        var last = named.Contains("ResetLink") ? HtmlEncoder.Default.Encode(MessageKit.ResetLink) + "</a>" : MessageKit.Code;
        sent.BodyHtml.Should().EndWith($"{last}</p></body></html>");
        sent.BodyText.Should().EndWith(named.Contains("ResetLink") ? MessageKit.ResetLink : MessageKit.Code);
        kit.Log.Entries.Should().ContainSingle().Which.Message.Should().Contain($"template version 7, at {named}, site , 1 in all");
    }

    [Fact]
    public async Task AFilterThatChangesAValue_IsFound_InTheSubjectAndInThePlainText()
    {
        const string changes = "Code {{ OtpCode | slice: 0, 3 }}";

        (await new MessageKit().PublishAsync(Shown, null, changes)).IsError.Should().BeTrue();
        (await new MessageKit().PublishAsync(Shown, changes + " {{ OtpCode }}")).IsError.Should().BeTrue();
    }

    /// <summary>What keeps every letter of the value is no violation, and prints it whole.</summary>
    [Theory]
    [InlineData("raw"), InlineData("escape"), InlineData("escape_once"), InlineData("strip"), InlineData("lstrip"), InlineData("rstrip")]
    [InlineData("strip_html"), InlineData("strip_newlines"), InlineData("newline_to_br"), InlineData("url_encode"), InlineData("downcase")]
    [InlineData("append: '!'"), InlineData("prepend: 'No. '"), InlineData("default: '-'"), InlineData("raw | strip | escape")]
    public async Task AFilterThatKeepsAValue_ChangesNothing(string filter)
    {
        var body = $$$"""<p>{{ OtpCode | {{{filter}}} }}</p>{% if OtpCode contains "7" %}{% endif %}{{ UserName | upcase }}""";
        var kit = new MessageKit();

        var sent = await kit.SendAsync(body);

        sent.BodyHtml.Should().Contain(MessageKit.Code).And.EndWith("</p>JANE</body></html>");
        kit.Log.Entries.Should().BeEmpty();
        (await new MessageKit().PublishAsync(body)).IsError.Should().BeFalse();
    }

    /// <summary>The value stood only in an address: it is put back in the design and in the plain text, which had none.</summary>
    [Fact]
    public async Task AValueThatWasOnlyInAnAddress_IsPutBackInThePlainTextToo()
    {
        var sent = await new MessageKit().SendAsync("""<img src="https://other.example/{{ OtpCode }}">""", "Hello");

        sent.BodyHtml.Should().Contain($"<p>{MessageKit.Code}</p></body>").And.NotContain("other.example");
        sent.BodyText.Should().Be($"Hello\n{MessageKit.ResetLink}\n{MessageKit.Code}");
    }

    [Fact]
    public async Task TheMarker_IsNewForEveryMessage()
    {
        var kit = new MessageKit();
        var sent = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            sent.Add((await kit.SendAsync("""<i>{{ OtpCode | slice: 0, 27 }}</i>""" + Shown)).BodyHtml);
        }

        sent.Should().OnlyHaveUniqueItems().And.OnlyContain(html => Regex.IsMatch(html, "<i>[a-z]{27}</i>"));
    }

    [Theory]
    [InlineData("""{{ OtpCode }}""", "code 482915")]
    [InlineData("https://other.example/{{ OtpCode }}", "https://other.example/ 482915")]
    [InlineData("{{ OtpCode }}@other.example", " 482915 @other.example")]
    [InlineData("other.example{{ OtpCode }}", "other.example 482915")]
    public async Task ThePlainText_AndTheSubject_KeepAValueApartFromAnAddress(string written, string arrives)
    {
        var isFine = arrives.StartsWith("code", StringComparison.Ordinal);
        var line = "code " + written;

        var kit = new MessageKit();
        var sent = await kit.SendAsync(Shown, line, line);

        sent.BodyText.Should().Contain(arrives);
        sent.Subject.Should().Contain(arrives);
        sent.BodyHtml.Should().Contain(Shown.Replace("{{ OtpCode }}", MessageKit.Code));
        kit.Log.Entries.Should().HaveCount(isFine ? 0 : 1);
        (await new MessageKit().PublishAsync(Shown, line)).IsError.Should().Be(!isFine);
        (await new MessageKit().PublishAsync(Shown, null, line)).IsError.Should().Be(!isFine);
    }

    /// <summary>A program takes all that is between the signs as one address, spaces and all, so the value goes to a line of its own.</summary>
    [Theory]
    [InlineData("Open <https://other.example/?x={{ OtpCode }}> now", "Open <https://other.example/?x=> now")]
    [InlineData("Open <https://other.example/?x= {{ OtpCode }}> now", "Open <https://other.example/?x= > now")]
    [InlineData("Open \"https://other.example/?x=\n{{ OtpCode }}\" now", "Open \"https://other.example/?x=\n\" now")]
    public async Task ThePlainText_TakesAValueOutOfAnAddressBetweenSigns(string written, string left)
    {
        var kit = new MessageKit();

        var sent = await kit.SendAsync(Shown, written);

        sent.BodyText.Should().Be($"{left}\n{MessageKit.Code}");
        sent.BodyHtml.Should().Contain(MessageKit.Code);
        kit.Log.Entries.Should().ContainSingle().Which.Message.Should().Contain("at {{ OtpCode }}, site other.example, 1 in all");
        (await new MessageKit().PublishAsync(Shown, written)).IsError.Should().BeTrue();
    }

    /// <summary>
    /// A space in an element of its own can be hidden with it, and an element can say of itself that it starts no
    /// line, or is not shown.
    /// </summary>
    [Theory]
    [InlineData("<p>{0}<span> </span>{1}</p>")]
    [InlineData("<p>{0}<b> </b><i>{1}</i></p>")]
    [InlineData("""<p>{0}<br style="display:contents">{1}</p>""")]
    [InlineData("""<p>{0}<br hidden>{1}</p>""")]
    [InlineData("""<div>{0}<hr style="color:red; DISPLAY : none !important">{1}</div>""")]
    [InlineData("""<div>{0}<hr style="d\69splay/* : */:none">{1}</div>""")]
    [InlineData("""<div>{0}<div style="visibility:hidden"></div>{1}</div>""")]
    [InlineData("""<div>{0}<div style="all:unset">{1}</div></div>""")]
    [InlineData("""<div>{0}<div style="display:var(--x)">{1}</div></div>""")]
    [InlineData("""<div>{0}<div style="display:flow-root inline">{1}</div></div>""")]
    [InlineData("""<div>{0}<div style="display:block;display:inline">{1}</div></div>""")]
    [InlineData("""<div>{0}<div style="display:table-cell">{1}</div></div>""")]
    [InlineData("""<div>{0}<table style="display:inline-table"><tr style="display:inline"><td style="display:inline">{1}</td></tr></table></div>""")]
    public async Task ASpaceOrALineThatCanBeMissing_KeepsNothingApart(string body)
    {
        body = body.Replace("{0}", "https://other.example/?x=").Replace("{1}", "{{ OtpCode }}");

        (await new MessageKit().PublishAsync(body)).IsError.Should().BeTrue();
        (await new MessageKit().SendAsync(body)).BodyHtml.Should().Contain($"&nbsp;{MessageKit.Code}&nbsp;");
    }

    /// <summary>A space in an element that holds the code as well, or a line. No style sheet is read for this.</summary>
    [Theory]
    [InlineData("<p>{0}<b> {1} </b></p>")]
    [InlineData("<p>{0} <wbr>{1}</p>")]
    [InlineData("<div>{0} <span><b>{1}</b></span></div>")]
    [InlineData("<p>{0}<br>{1}</p>")]
    [InlineData("<div><p>{0}</p>{1}</div>")]
    [InlineData("<div>{0}<div>{1}</div></div>")]
    [InlineData("<ul><li>{0}</li><li>{1}</li></ul>")]
    [InlineData("<table><tr><td>{0}</td><td>{1}</td></tr></table>")]
    [InlineData("<table><tr><td>{0}</td></tr><tr><td>{1}</td></tr></table>")]
    [InlineData("""<table><tr><td>{0}</td><td style="display:none"></td><td style="display:table-cell">{1}</td></tr></table>""")]
    [InlineData("""<p>{0} <span style="display:inline-block">{1}</span></p>""")]
    [InlineData("""<p>{0}<span style="display:inline-block">&nbsp;{1}</span></p>""")]
    [InlineData("""<div>{0}<div style="display:block !important;visibility:visible;backface-visibility:hidden">{1}</div></div>""")]
    [InlineData("""<style>br{display:none}</style><p>{0}<br>{1}</p>""")]
    public async Task ASpaceOrALineThatIsThere_KeepsTheValueApart(string body)
    {
        body = body.Replace("{0}", "https://other.example/?x=").Replace("{1}", "{{ OtpCode }}");

        (await new MessageKit().PublishAsync(body)).IsError.Should().BeFalse();
    }

    /// <summary>The text made from the HTML puts the address of a link beside its words, and so next to a code. No administrator wrote that, so nothing is said.</summary>
    [Fact]
    public async Task ThePlainText_MadeFromTheHtml_IsMendedWithoutAWord()
    {
        const string body = """<p><a href="https://cdn.example.net/help">Help</a><b>{{ OtpCode }}</b></p>""";
        var kit = new MessageKit();

        var sent = await kit.SendAsync(body);

        sent.BodyText.Trim().Should().Be($"Help (https://cdn.example.net/help) {MessageKit.Code}");
        sent.BodyHtml.Should().Contain($"Help</a><b>{MessageKit.Code}</b>");
        kit.Log.Entries.Should().BeEmpty();
    }

    /// <summary>What is wrong goes, and only that: the text around it, the design and the values stay as they were written.</summary>
    [Theory]
    [InlineData("""<svg width="9"><path d="M0"/></svg><b CLASS='x'>b</b>""", """<b CLASS='x'>b</b>""")]
    [InlineData("""<iframe src="https://other.example/a"></iframe><b>b</b>""", "<b>b</b>")]
    [InlineData("""<object><object></object></object ><b>b</b>""", "<b>b</b>")]
    [InlineData("""<base href="https://other.example/"><b>b</b>""", "<b>b</b>")]
    [InlineData("""<table width=9 background="https://other.example/a.png" align='left'>""", """<table width=9 align='left'>""")]
    [InlineData("""<img src="https://other.example/a.png" loading=lazy alt="a">""", """<img src="https://other.example/a.png" alt="a">""")]
    [InlineData("""<p style="color:red;background:url('https://other.example/a.png');margin:0">b</p>""", """<p style="color:red;margin:0">b</p>""")]
    [InlineData("""<p style="background:url(//other.example/a)">b</p>""", "<p>b</p>")]
    [InlineData("""<img src="https://other.example/a.png" alt="{{ OtpCode }}">""", """<img src="https://other.example/a.png">""")]
    [InlineData("""<title>a <b>{{ OtpCode }}</b></title><b>b</b>""", "<title>a &lt;b>&lt;/b></title><b>b</b>")]
    [InlineData("""<title><!--a--></title><b>b</b>""", "<title>&lt;!--a--></title><b>b</b>")]
    [InlineData("""<b>b</b class='x'><b>b</b / >""", "<b>b</b><b>b</b / >")]
    [InlineData("""<b title='"<i>" & more' TITLE=x hidden/>b</b>""", """<b title="&quot;&lt;i>&quot; &amp; more" hidden="" />b</b>""")]
    [InlineData("<b\u00a0class='x'>b</b><b class='x'\u00a0id=y>b</b>", "b</b><b class=\"x\">b</b>")]
    [InlineData("""<b "x" class='y'>b</b><b class=a"b>b</b>""", """<b class="y">b</b><b class="a&quot;b">b</b>""")]
    [InlineData("""<b title= class="x">b</b><b title=>b</b>""", """<b title="class=&quot;x&quot;">b</b><b title=>b</b>""")]
    [InlineData("""<b>1 <2, a <= b, a < b, a <\u00e9, <<""", """<b>1 <2, a <= b, a < b, a &lt;\u00e9, &lt;&lt;""")]
    [InlineData("""<style>/* <b> <b x> <!x> */a{color:red}</style><b>b</b>""", "<style>/* <b>  b x>  !x> */a{color:red}</style><b>b</b>")]
    [InlineData("""<style><!--a{color:red}--></style><style><!--a{color:red}</style><b>b</b>""", "<style><!--a{color:red}--></style><style> a{color:red}</style><b>b</b>")]
    [InlineData("""<!DOCTYPE html "<b x=1"><b>b</b>""", "<!DOCTYPE html><b>b</b>")]
    [InlineData("""<!--[if mso]><v:fill src="https://other.example/a.png" type="tile"/><![endif]--><b>b</b>""", """<!--[if mso]><v:fill type="tile"/><![endif]--><b>b</b>""")]
    [InlineData("""<p>https://other.example/<b>{{ OtpCode }}</b></p>""", "<p>https://other.example/<b>&nbsp;482915&nbsp;</b></p>")]
    public async Task Send_TakesOutOnlyWhatIsWrong(string written, string left)
    {
        var sent = await new MessageKit().SendAsync(Shown + written + "<i>i</i>");

        sent.BodyHtml.Should().Be($"<html><body><p>{MessageKit.Code}</p>{left}<i>i</i></body></html>");
    }

    /// <summary>Programs would cut each of these in another place, so the refusal says which tag it is, or that it stands in the words.</summary>
    [Theory]
    [InlineData("<p>a</p class=x>", "</p>")]
    [InlineData("<p title='<b>'>a</p>", "<p>")]
    [InlineData("<p\ttitle='a'\u00a0id=x>a</p>", "<p>")]
    [InlineData("<title><b></title>", "<title>")]
    [InlineData("<style>/* <b x> */</style>", "<style>")]
    [InlineData("<!doctype html '<b'>", "<!DOCTYPE>")]
    [InlineData("a <\u00e9", "<")]
    [InlineData("<!--[if mso]><p>a</p class=x><![endif]-->", "</p>")]
    public async Task ATagThatIsNotPlain_IsRefused_ByItsName(string written, string place)
    {
        var result = await new MessageKit().PublishAsync(Shown + written);

        result.FirstError.Metadata!["args"].Should().BeOfType<object[]>().Which.Should().Equal("en", place, "-");
    }

    /// <summary>A code or a link that the template forgot, or lost, still arrives, on lines of its own at the end.</summary>
    [Fact]
    public async Task AMessageThatShowsNoValue_GetsThemAllAtItsEnd_TheLinkFirst()
    {
        var kit = new MessageKit();

        var sent = await kit.SendAsync("<p>Hello {{ UserName }}</p>");

        var link = HtmlEncoder.Default.Encode(MessageKit.ResetLink);
        sent.BodyHtml.Should().Be(
            $"<html><body><p>Hello Jane</p><p><a href=\"{link}\">{link}</a></p><p>{MessageKit.Code}</p></body></html>");
        kit.Log.Entries.Should().ContainSingle().Which.Message.Should().Contain("at {{ ResetLink }}, site , 1 in all");
    }

    /// <summary>A design that cannot be mended is left out: the plain text goes alone, with the values it had not shown.</summary>
    [Fact]
    public async Task AMessageThatCannotBeMended_IsSentAsPlainText_WithItsValues()
    {
        var sent = await new MessageKit().SendAsync(Shown + """<img src="https://other.example/a.png" alt="never closed""", "Hello {{ UserName }}");

        sent.BodyHtml.Should().BeEmpty();
        sent.BodyText.Should().Be($"Hello Jane\n{MessageKit.ResetLink}\n{MessageKit.Code}");
    }

    /// <summary>Refused for what it is, even when nothing in it is an address.</summary>
    [Theory]
    [InlineData("iframe"), InlineData("frameset"), InlineData("object"), InlineData("applet"), InlineData("template"), InlineData("script")]
    [InlineData("base"), InlineData("link"), InlineData("embed")]
    [InlineData("svg"), InlineData("math"), InlineData("noscript"), InlineData("noframes"), InlineData("noembed"), InlineData("textarea")]
    [InlineData("xmp"), InlineData("plaintext"), InlineData("select")]
    public async Task ATagThatHoldsAnotherDocument_OrIsReadInTwoWays_IsRefused(string tag)
    {
        var kit = new MessageKit();

        // A frameset stands in place of the body.
        var result = tag is "frameset"
            ? await kit.PublishLayoutAsync("<html><head></head><frameset><frame></frameset></html>")
            : await kit.PublishAsync($"{Shown}<{tag}></{tag}>");

        result.FirstError.Code.Should().Be(NotificationErrors.UnsafeContent("en", "x", "").Code);
        result.FirstError.Metadata!["args"].Should().BeOfType<object[]>().Which[1].Should().Be($"<{tag}>");
    }

    /// <summary>
    /// Design tools write this part for Outlook in the head of a message. Without an =, a quote or a comment in it
    /// every program ends it at the same place. With one of them, or for other programs, it is refused as before.
    /// </summary>
    [Theory]
    [InlineData("<!--[if mso]><noscript><xml><o:AllowPNG/></xml></noscript><![endif]-->", null)]
    [InlineData("<noscript><xml><o:AllowPNG/></xml></noscript>", "<noscript>")]
    [InlineData("<!--[if mso]><noscript><p title=a></p></noscript><![endif]-->", "<noscript>")]
    [InlineData("<!--[if mso]><noscript class><p>\"</p></noscript><![endif]-->", "<noscript>")]
    [InlineData("<!--[if mso]><noscript><p>'</p></noscript><![endif]-->", "<noscript>")]
    [InlineData("<!--[if mso]><noscript><![CDATA[ ]]></noscript><![endif]-->", "<noscript>")]
    [InlineData("<!--[if mso]><noscript><p></p><![endif]-->", "<noscript>")]
    [InlineData("<!--[if mso]><noscript><style>@import //other.example/a;</style></noscript><![endif]-->", "<style>")]
    [InlineData("<!--[if mso]><noscript><svg></svg></noscript><![endif]-->", "<svg>")]
    public async Task ANoScriptPart_IsFine_OnlyInOutlook_AndOnlyWithoutAQuote(string part, string? refused)
    {
        var result = await new MessageKit().PublishAsync(part + Shown);

        (result.IsError ? ((object[])result.FirstError.Metadata!["args"])[1] : null).Should().Be(refused);
    }

    /// <summary>Publishing is not the only way an administrator sees a draft: a preview and a test message refuse the same.</summary>
    [Theory]
    [InlineData(Shown, true)]
    [InlineData("""<img src="https://other.example/{{ OtpCode }}">""", false)]
    public async Task ADraft_IsRefused_WhereverItIsRendered(string body, bool isFine)
    {
        var draft = new NotificationContentRenderRequest { LanguageCode = "en", Subject = "Hello", BodyHtml = body, Variables = MessageKit.Values() };

        var rendered = await new MessageKit().Service.RenderContentAsync(draft, CancellationToken.None);

        rendered.IsError.Should().Be(!isFine);
        rendered.ErrorsOrEmptyList.Should().OnlyContain(error => error.Code == NotificationErrors.UnsafeContent("en", "x", "").Code);
    }

    /// <summary>
    /// The page of sent messages shows a subject when its template names no code and no link, so no other way may
    /// put one in it.
    /// </summary>
    [Theory]
    [InlineData("{% assign name = 'Otp' | append: 'Code' %}{{ name }} {{ this[name] }}", "OtpCode ")]
    [InlineData("{% capture name %}Otp{% endcapture %}{% capture all %}{{ name }}Code{% endcapture %}{{ all }}{{ UserName[all] }}", "OtpCode")]
    [InlineData("All: {% for value in this %}{{ value }}{% endfor %}", "All: ")]
    public async Task ASubject_HoldsACodeOnlyWhenItNamesIt(string subject, string shown)
    {
        var sent = await new MessageKit().SendAsync("<p>{{ OtpCode }}</p>", subject: subject);

        sent.Subject.Should().Be(shown);
    }

    /// <summary>A browser saves lines with two characters, and the parser reads them as one.</summary>
    [Fact]
    public async Task AMessageWithWindowsLines_IsLeftAsItIs()
    {
        const string body = "<p>Hello</p>\r\n<!--[if mso]>\r\n<p>x</p>\r\n<![endif]-->\r\n<p>{{ OtpCode }}</p>\r\n";
        var kit = new MessageKit();

        var sent = await kit.SendAsync(body);

        sent.BodyHtml.Should().Be($"<html><body>{body.Replace("{{ OtpCode }}", MessageKit.Code)}</body></html>");
        kit.Log.Entries.Should().BeEmpty();
        (await new MessageKit().PublishAsync(body)).IsError.Should().BeFalse();
    }

    /// <summary>One value shown is enough: an invitation may leave out the code to type by hand.</summary>
    [Fact]
    public async Task AMessageThatShowsOneOfItsValues_IsLeftAsItIs()
    {
        const string body = """<p><a href="{{ ResetLink }}">Reset</a></p>""";
        var kit = new MessageKit();

        var sent = await kit.SendAsync(body);

        sent.BodyHtml.Should().NotContain(MessageKit.Code);
        kit.Log.Entries.Should().BeEmpty();
        (await new MessageKit().PublishAsync(body)).IsError.Should().BeFalse();
    }

    [Theory]
    [InlineData("""<p style="display:none"></p>""")]
    [InlineData("<title>{{ OtpCode }}</title>")]
    [InlineData("<datalist><option>{{ OtpCode }}</option></datalist>")]
    [InlineData("<!-- {{ OtpCode }} -->")]
    [InlineData("<!--[if mso]><p>{{ OtpCode }}</p><![endif]-->")]
    public async Task AValueWhereNobodyReadsIt_IsNotShown(string hidden)
    {
        (await new MessageKit().PublishAsync(hidden)).FirstError.Code.Should().Be(NotificationErrors.UnsafeContent("en", "x", "").Code);

        var kit = new MessageKit();
        var sent = await kit.SendAsync(hidden);

        sent.BodyHtml.Should().Contain($"<p>{MessageKit.Code}</p></body>");
        kit.Log.Entries.Should().ContainSingle();
    }

    /// <summary>Whatever an administrator writes in the sample data, the check looks at the message as if the values were there.</summary>
    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"-\"")]
    [InlineData("482915")]
    [InlineData("true")]
    [InlineData("null")]
    public async Task PublishAndRollback_Refuse_WhateverTheSampleDataSays(string sample)
    {
        const string body = """<p>{{ OtpCode }}</p><img src="https://other.example/{{ OtpCode }}">""";

        (await new MessageKit { SampleCode = sample }.PublishAsync(body)).IsError.Should().BeTrue();
        (await new MessageKit { SampleCode = sample }.RollbackAsync(body)).IsError.Should().BeTrue();
        (await new MessageKit { SampleCode = sample }.PublishAsync(Shown)).IsError.Should().BeFalse();
    }

    [Fact]
    public async Task ARefusal_NamesTheLanguageThePlaceAndTheSite_NeverAValue()
    {
        var error = (await new MessageKit().PublishAsync(Shown + """<p data-src="https://{{ UserName }}.other.example/{{ OtpCode }}">x</p>""")).FirstError;

        error.Metadata!["args"].Should().BeOfType<object[]>().Which.Should().Equal("en", "<p data-src>", "other.example");
        error.Description.Should().NotContain(MessageKit.Code).And.NotContain("Jane");
    }

    /// <summary>The link of the message is the address of a button for Outlook too, which draws it from a comment of its own.</summary>
    [Fact]
    public async Task AButtonForOutlook_KeepsItsLink()
    {
        const string body = """
            <!--[if mso]><v:roundrect href="{{ ResetLink }}"><center>Reset</center></v:roundrect><![endif]-->
            <!--[if !mso]><!-- --><a href="{{ ResetLink }}">Reset</a><!--<![endif]-->
            """;
        var kit = new MessageKit();

        var sent = await kit.SendAsync(body);

        sent.BodyHtml.Split(HtmlEncoder.Default.Encode(MessageKit.ResetLink)).Should().HaveCount(3);
        kit.Log.Entries.Should().BeEmpty();
        (await new MessageKit().PublishAsync(body)).IsError.Should().BeFalse();
        (await new MessageKit().PublishAsync(body.Replace("<a href=\"{{ ResetLink }}\">", "<a>"))).IsError
            .Should().BeTrue("then only Outlook would show the link");
    }

    /// <summary>What a person called themselves is their text: it is shown, and joins nothing.</summary>
    [Fact]
    public async Task AValueThatIsAnAddress_ChangesNothing()
    {
        var values = MessageKit.Values();
        values["UserName"] = "Jane https://jane.example.org/me";
        var kit = new MessageKit();

        var sent = await kit.SendAsync("""<p>Hi {{ UserName }}, {{ OtpCode }}</p><img src="https://cdn.example.net/logo.png" alt="Sent to {{ UserName }}">""", values: values);

        kit.Log.Entries.Should().BeEmpty();
        sent.BodyHtml.Should().Contain("https://cdn.example.net/logo.png").And.Contain("https://jane.example.org/me");
    }

    [Fact]
    public async Task AMessageWithoutACodeOrALink_IsSentAsItIs()
    {
        var kit = new MessageKit();

        var sent = await kit.SendAsync("<p>Hello {{ UserName }}</p>", values: new() { ["UserName"] = "Jane" });

        sent.BodyHtml.Should().Be("<html><body><p>Hello Jane</p></body></html>");
        kit.Log.Entries.Should().BeEmpty();
    }
}
