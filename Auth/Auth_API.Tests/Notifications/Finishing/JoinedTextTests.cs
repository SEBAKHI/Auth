using Auth.Infrastructure.Notifications.Finishing;

namespace Auth_API.Tests.Notifications.Finishing;

/// <summary>A value in the text stands by itself, or a mail program could make it part of a link.</summary>
public class JoinedTextTests
{
    private const string Value = "VALUE";

    private static string? HostOf(string text)
    {
        var at = text.IndexOf(Value, StringComparison.Ordinal);
        return JoinedText.WordAt(text, at, at + Value.Length).Host;
    }

    [Theory]
    [InlineData("https://other.example/VALUE", "other.example")]
    [InlineData("see //other/VALUE", "")]
    [InlineData("VALUE.other.example", "VALUE.other.example")]
    [InlineData("other.example?c=VALUE", "other.example")]
    [InlineData("192.0.2.1/VALUE", "192.0.2.1")]
    [InlineData("VALUE@other.example", "other.example")]
    [InlineData("name@VALUE", "")]
    [InlineData("other.\u200bexample/VALUE", "other.example")]
    [InlineData("Your code is VALUE.Thanks", "VALUE.Thanks")]
    public void JoinedToAnAddress(string text, string host) => HostOf(text).Should().Be(host);

    [Theory]
    [InlineData("VALUE")]
    [InlineData("Your code is VALUE.")]
    [InlineData("Your code is VALUE. Thanks")]
    [InlineData("(VALUE), \"VALUE\"")]
    [InlineData("https://other.example/ VALUE")]
    [InlineData("other.example\u00a0VALUE")]
    [InlineData("other.example\nVALUE")]
    [InlineData("您的验证码是VALUE。请勿")]
    [InlineData("رمزك:VALUE، لا تشاركه")]
    public void ByItself(string text) => HostOf(text).Should().BeNull();
}
