using Auth.Application.Configuration;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// Unit tests for EmailSettings URL construction. The emailed links are the only way
/// to the reset page and to an invitation, and each carries its whole credential, so
/// their shape is worth pinning down: the token stands after <c>#</c>, which a browser
/// sends to no server, and nowhere else (OI-330).
/// </summary>
public class EmailSettingsTests
{
    private static EmailSettings WithBaseUrl(string baseUrl) => new() { FrontendBaseUrl = baseUrl };

    /// <summary>The two links that carry a token: the page each opens, and what builds it.</summary>
    private static readonly Dictionary<string, Func<EmailSettings, string, string>> TokenLinks = new()
    {
        ["/reset-password"] = (settings, token) => settings.BuildPasswordResetUrl(token),
        ["/accept-invitation"] = (settings, token) => settings.BuildInvitationUrl(token),
    };

    public static TheoryData<string> TokenPages => new(TokenLinks.Keys);

    [Theory]
    [MemberData(nameof(TokenPages))]
    public void ATokenLink_CarriesItsTokenAfterTheHash_AndNowhereElse(string page)
    {
        var url = new Uri(TokenLinks[page](WithBaseUrl("https://accounts.example.com"), "plain-token"));

        url.GetLeftPart(UriPartial.Path).Should().Be($"https://accounts.example.com{page}");
        url.Query.Should().BeEmpty("a query is sent to the server");
        url.Fragment.Should().Be("#token=plain-token");
    }

    [Theory]
    [MemberData(nameof(TokenPages))]
    public void ATokenLink_DoesNotDoubleUpSlashes(string page) =>
        TokenLinks[page](WithBaseUrl("https://accounts.example.com/"), "plain-token")
            .Should().Be($"https://accounts.example.com{page}#token=plain-token");

    [Theory]
    [MemberData(nameof(TokenPages))]
    public void ATokenLink_EscapesTheCharactersThatWouldBreakItsToken(string page) =>
        // Generated tokens are URL-safe base64, but escaping must not be dropped:
        // an unescaped '+' or '&' would silently truncate or corrupt the token.
        TokenLinks[page](WithBaseUrl("https://accounts.example.com"), "a+b/c=d&e")
            .Should().Be($"https://accounts.example.com{page}#token=a%2Bb%2Fc%3Dd%26e");

    [Fact]
    public void BuildFrontendUrl_AppendsPathToConfiguredBase()
    {
        var settings = WithBaseUrl("https://accounts.example.com");

        settings.BuildFrontendUrl("/organizations?tab=members")
            .Should().Be("https://accounts.example.com/organizations?tab=members");
    }
}
