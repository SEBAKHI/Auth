using System.Text.Json;
using Auth.Application.Configuration;
using Auth.Application.Features.Discovery.GetDiscoveryDocument;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Discovery;

/// <summary>
/// OI-155 PR B2, TB2-10: the discovery document lists back-channel logout under the two members
/// of OpenID Connect Back-Channel Logout 1.0 §2.1, once the server sends logout tokens. A relying
/// party reads them before it registers an address; every other member is unchanged (the existing
/// discovery tests pass unmodified).
/// </summary>
public class BackchannelLogoutDiscoveryTests
{
    private readonly GetDiscoveryDocumentQueryHandler _handler =
        new(TestHelpers.CreateOptions(new JwtSettings { Issuer = "https://auth.example.com" }));

    [Fact]
    public async Task TheDocument_AdvertisesBackchannelLogout_WithTheSessionId()
    {
        var result = await _handler.Handle(new GetDiscoveryDocumentQuery("https://auth.example.com"), CancellationToken.None);

        result.Value.BackchannelLogoutSupported.Should().BeTrue();
        result.Value.BackchannelLogoutSessionSupported.Should().BeTrue("every logout token carries sid");
    }

    [Fact]
    public async Task TheMembers_HaveTheSpecificationsNames()
    {
        var result = await _handler.Handle(new GetDiscoveryDocumentQuery("https://auth.example.com"), CancellationToken.None);

        var json = JsonSerializer.Serialize(result.Value);

        json.Should().Contain("\"backchannel_logout_supported\":true");
        json.Should().Contain("\"backchannel_logout_session_supported\":true");
        json.Should().NotContain("frontchannel_logout", "front-channel logout is not offered (ADR 0005)");
    }
}
