using Auth.Infrastructure.Notifications.Finishing;

namespace Auth_API.Tests.Notifications.Finishing;

/// <summary>A value in the text stands by itself, or a mail program could make it part of a link.</summary>
public class ShownTextTests
{
    private const string Value = "VALUE";

    private static string? HostOf(string text)
    {
        var shown = ShownText.Of(text);
        var at = shown.Text.IndexOf(Value, StringComparison.Ordinal);
        var value = new MessageSecrets.Occurrence(new("OtpCode", "1", Value, false), string.Empty, at, at + Value.Length);
        return shown.FindJoined([value]).Select(shown.HostOf).SingleOrDefault();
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
    [InlineData("<https://other.example/?x= VALUE>", "other.example")]
    [InlineData("< URL: h ttps://other.example/ \n VALUE and more>", "other.example")]
    [InlineData("\"www.other.example VALUE\"", "www.other.example")]
    [InlineData("<mailto:name@other.example?subject= VALUE>", "other.example")]
    public void JoinedToAnAddress(string text, string host) => HostOf(text).Should().Be(host);

    [Theory]
    [InlineData("VALUE")]
    [InlineData("Your code is VALUE.")]
    [InlineData("Your code is VALUE. Thanks")]
    [InlineData("(VALUE), \"VALUE\"")]
    [InlineData("https://other.example/ VALUE")]
    [InlineData("other.example\u00a0VALUE")]
    [InlineData("other.example\nVALUE")]
    [InlineData("<https://other.example/> VALUE <https://other.example/>")]
    [InlineData("\"https://other.example/\" VALUE \"other\"")]
    [InlineData("<https://other.example/ VALUE")]
    [InlineData("<VALUE> https://other.example/")]
    [InlineData("1 < 2 https://other.example/ VALUE >")]
    [InlineData("您的验证码是VALUE。请勿")]
    [InlineData("رمزك:VALUE، لا تشاركه")]
    public void ByItself(string text) => HostOf(text).Should().BeNull();
}
