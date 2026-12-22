using Auth.Infrastructure.Notifications.Finishing;

namespace Auth_API.Tests.Notifications.Finishing;

/// <summary>A cut takes out what it names and leaves every other character as it was written.</summary>
public class EditTests
{
    private static string Cut(string html, IEnumerable<Edit> edits) => Edit.Apply(html, edits);

    [Theory]
    [InlineData("<img src=\"a\" alt='b'>", "<img alt='b'>")]
    [InlineData("<IMG\n SRC = 'a' alt=b/>", "<IMG alt=b/>")]
    [InlineData("<img src=a>", "<img>")]
    [InlineData("<img alt=\"src=x\" src=\"a>b\" src=c width=1>", "<img alt=\"src=x\" width=1>")]
    [InlineData("<img src>", "<img>")]
    [InlineData("<img src=>", "<img>")]
    public void AnAttribute(string html, string expected) => Cut(html, new WrittenTags(html).OfAttribute(0, "src")).Should().Be(expected);

    [Fact]
    public void AnAttribute_MayGetAnotherValue()
    {
        const string html = "<p style=\"a\" class=c style=b>";

        Cut(html, new WrittenTags(html).OfAttribute(0, "style", "color:red")).Should().Be("<p style=\"color:red\" class=c>");
        Cut(html, new WrittenTags(html).OfAttribute(0, "style", " ")).Should().Be("<p class=c>");
    }

    [Theory]
    [InlineData("a<object data=x>b<object>c</object>d</object>e", "object", "ae")]
    [InlineData("a<iframe srcdoc=\"<p>\">b</IFRAME >e", "iframe", "ae")]
    [InlineData("a<base href=x>be", "base", "abe")]
    [InlineData("a<object data=x>be", "object", "abe")]
    [InlineData("a<object>b</objects>c</object>e", "object", "ae")]
    public void AnElement_GoesWithWhatIsInIt(string html, string name, string expected) => Cut(html, new WrittenTags(html).OfElement(1, name)).Should().Be(expected);

    [Fact]
    public void AStyle_IsRewrittenInPlace()
    {
        const string html = "<style media=all>abc</STYLE><p>abc</p>";

        Cut(html, new WrittenTags(html).OfStyle(0, css => css.ToUpperInvariant())).Should().Be("<style media=all>ABC</STYLE><p>abc</p>");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(99)]
    public void WhereNoTagStarts_NothingIsCut(int open)
    {
        const string html = "<p style=a>text</p>";

        new WrittenTags(html).OfAttribute(open, "style").Should().BeEmpty();
        new WrittenTags(html).OfElement(open, "p").Should().BeEmpty();
        new WrittenTags(html).OfStyle(open, css => css).Should().BeEmpty();
    }

    [Fact]
    public void ACutInsideAnother_GoesWithIt() =>
        Edit.Apply("0123456789", [new(4, 5, "x"), new(2, 7, ""), new(8, 8, " "), new(2, 7, "")]).Should().Be("017 89");
}
