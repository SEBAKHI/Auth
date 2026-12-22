using Auth.Infrastructure.Notifications.Finishing;

namespace Auth_API.Tests.Notifications.Finishing;

/// <summary>What counts as an address on the network, in an attribute and in a style.</summary>
public class OutsideAddressesTests
{
    private const string Images = "https://auth.example.com/uploads/images";

    private readonly OutsideAddresses _addresses = new(Images);

    [Theory]
    [InlineData("https://other.example/a", "other.example")]
    [InlineData("HTTPS://other.example", "other.example")]
    [InlineData("https:other.example/a", "other.example")]
    [InlineData("//other.example/a", "other.example")]
    [InlineData("\\\\other.example\\share", "other.example")]
    [InlineData("/\\other.example/a", "other.example")]
    [InlineData("/\t/other.example/a", "other.example")]
    [InlineData("ht\ntps://other.example/a", "other.example")]
    [InlineData("https://name:word@other.example:8443/a", "other.example:8443")]
    [InlineData("one.png 1x, https://other.example/a 2x", "other.example")]
    [InlineData("data:text/html,x", "")]
    [InlineData("data:image/png;base64,AAAA", "")]
    [InlineData("https://auth.example.com/connect/authorize", "auth.example.com")]
    [InlineData(Images + "/ab/cd.png?next=1", "auth.example.com")]
    [InlineData(Images + "/../../connect", "auth.example.com")]
    [InlineData(Images + "/%2e%2e/connect", "auth.example.com")]
    public void AnAddress_IsFound_WithItsHost(string value, string host) =>
        _addresses.HostIn(OutsideAddresses.Plain(value), mayHoldImageData: false).Should().Be(host);

    [Theory]
    [InlineData(Images + "/ab/cd.png")]
    [InlineData("cid:logo")]
    [InlineData("logo.png")]
    [InlineData("/uploads/logo.png")]
    [InlineData("width=device-width, initial-scale=1.0")]
    [InlineData("")]
    public void WhatAsksNothingOfAnotherSite_IsNot(string value) =>
        _addresses.HostIn(OutsideAddresses.Plain(value), mayHoldImageData: false).Should().BeNull();

    [Fact]
    public void ImageData_CountsOnlyWhereNoImageBelongs()
    {
        _addresses.HostIn("data:image/png;base64,AA//AA", mayHoldImageData: true).Should().BeNull();
        _addresses.HostIn("data:text/html,x", mayHoldImageData: true).Should().Be("");
    }

    /// <summary>The default is a path on the same host: nothing outside is excused by it.</summary>
    [Theory]
    [InlineData("/uploads/images")]
    [InlineData("")]
    [InlineData(null)]
    public void AnImageAddressWithoutAHost_ExcusesNothing(string? images) =>
        new OutsideAddresses(images).HostIn(Images + "/ab/cd.png", mayHoldImageData: false).Should().Be("auth.example.com");

    [Theory]
    [InlineData("a{background:url(https://other.example/a)}")]
    [InlineData("a{background:url('//other.example/a')}")]
    [InlineData("a{background:url(https\\3a //other.example/a)}")]
    [InlineData("a{background:\\75 rl(\\68 ttps:\\2f\\2f other.example/a)}")]
    [InlineData("a{background:image-set(\"htt\\\nps://other.example/a\" 1x)}")]
    [InlineData("a{background:image-set(\"ht\ttps://other.example/a\" 1x)}")]
    [InlineData("a{background:url(\"/\\a /other.example/a\")}")]
    [InlineData("a{background:image-set(/**/\"//other.example/a\" 1x)}")]
    [InlineData("a{--x:\\[;background:image-set(\"https://other.example/a\" 1x)}")]
    [InlineData("@import \"https://other.example/a\";")]
    [InlineData("/* https://other.example/a */ a{color:red}")]
    [InlineData("a[href=\"https://other.example/a\"]{color:red}")]
    [InlineData("/*data:image/x*/@import\"https://other.example/a\";")]
    public void AStyle_ThatNamesAnotherSiteAnywhere_IsFound_AndTheCutTakesItOut(string css)
    {
        _addresses.HostInStyle(css).Should().Be("other.example");
        _addresses.HostInStyle(_addresses.Clean(css, _ => false)).Should().BeNull();
    }

    [Theory]
    [InlineData("a{background:url(" + Images + "/ab/cd.png)}")]
    [InlineData("a{background:url(\"data:image/png;base64,AA//AA\")}")]
    [InlineData("@font-face{font-family:x;src:url(data:font/woff2;base64,AA//AA)}")]
    [InlineData("a{color:#141414;margin:0 auto !important}")]
    [InlineData("/* one */\n/* two *//* three */a{color:red}")]
    public void AStyle_ThatAsksNothingOfAnotherSite_Passes(string css) => _addresses.HostInStyle(css).Should().BeNull();

    [Fact]
    public void TheCut_TakesTheDeclarationAlone()
    {
        const string css = """
            @import url("https://fonts.example.net/x.css");
            .a{color:red;background:url(https://other.example/a;b);margin:0}
            .b{background:url("data:image/png;base64,AAAA")}
            """;

        _addresses.Clean(css, _ => false).Should().Be("""

            .a{color:red;margin:0}
            .b{background:url("data:image/png;base64,AAAA")}
            """.ReplaceLineEndings(css.Contains('\r') ? "\r\n" : "\n"));
        _addresses.Clean(".a{color:red;content:\"qqq\";margin:0}", plain => plain.Contains("qqq", StringComparison.Ordinal))
            .Should().Be(".a{color:red;margin:0}");
    }

    /// <summary>The longest style a message can hold, and the worst shapes for it: the person waits for their code.</summary>
    [Theory]
    [InlineData("(")]
    [InlineData("\"")]
    [InlineData("/*")]
    [InlineData("\\")]
    [InlineData("data:image/")]
    [InlineData("a{b:c;")]
    [InlineData(Images + "/")]
    public void AStyleOfTheLongestLength_IsReadAtOnce(string piece)
    {
        var css = string.Concat(Enumerable.Repeat(piece, 100_000 / piece.Length)) + "https://other.example/a";

        var clock = System.Diagnostics.Stopwatch.StartNew();
        _addresses.HostInStyle(css);
        _addresses.Clean(css, _ => false);

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }
}
