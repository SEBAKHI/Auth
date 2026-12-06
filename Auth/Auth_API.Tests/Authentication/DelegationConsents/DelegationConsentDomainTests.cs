using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.ValueObjects;

namespace Auth_API.Tests.Authentication.DelegationConsents;

/// <summary>
/// OI-293 P5 (C3): the program address a consent is kept for, made from a redirect URI this server
/// validated or stored; and the agreement itself.
/// </summary>
public class DelegationConsentDomainTests
{
    [Theory]
    [InlineData("https://Chat.Example.com:443/cb", "https://chat.example.com")]
    [InlineData("https://app.example.com/callback?x=1#frag", "https://app.example.com")]
    [InlineData("https://app.example.com:8443/callback", "https://app.example.com:8443")]
    [InlineData("HTTPS://APP.EXAMPLE.COM/cb", "https://app.example.com")]
    [InlineData("http://localhost:5173/cb", "http://localhost:5173")]
    [InlineData("http://127.0.0.1/cb", "http://127.0.0.1")]
    [InlineData("http://[::1]:8080/cb", "http://[::1]:8080")]
    [InlineData("https://user:secret@app.example.com/cb", "https://app.example.com")]
    // REVIEW 196 F7: an internationalized host stays in its ASCII (punycode) form, as registered.
    [InlineData("https://xn--bcher-kva.example/cb", "https://xn--bcher-kva.example")]
    public void TryFrom_KeepsSchemeHostAndANonDefaultPort_InLowerCase(string redirectUri, string expected)
    {
        RedirectOrigin.TryFrom(redirectUri, out var origin).Should().BeTrue();

        origin!.Value.Should().Be(expected);
        origin.ToString().Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/relative/callback")]
    [InlineData("app.example.com/cb")]
    [InlineData("myapp://callback")]
    [InlineData("ftp://files.example.com/cb")]
    public void TryFrom_AnythingButAnAbsoluteHttpAddress_GivesNoOrigin(string? redirectUri)
    {
        RedirectOrigin.TryFrom(redirectUri, out var origin).Should().BeFalse();
        origin.Should().BeNull();
    }

    /// <summary>A host of <paramref name="length"/> characters, in labels a URI accepts.</summary>
    private static string HostOf(int length)
    {
        var labels = new List<string>();
        while (length > 0)
        {
            var label = Math.Min(60, length);
            labels.Add(new string('a', label));
            length -= label + 1;
        }

        return string.Join('.', labels);
    }

    [Fact]
    public void TryFrom_AnOriginOfThreeHundredCharacters_IsKept_AndOneMoreIsRefused_NeverCutShort()
    {
        // "https://" (8) + host + ":8443" (5): a host of 287 gives exactly the column's 300.
        var fits = $"https://{HostOf(287)}:8443/cb";
        var tooLong = $"https://{HostOf(288)}:8443/cb";

        RedirectOrigin.TryFrom(fits, out var origin).Should().BeTrue();
        origin!.Value.Should().HaveLength(RedirectOrigin.MaxLength);
        RedirectOrigin.MaxLength.Should().Be(300, "the DelegationConsents.RedirectOrigin column");

        RedirectOrigin.TryFrom(tooLong, out var refused).Should().BeFalse("an origin is never truncated to fit");
        refused.Should().BeNull();
    }

    [Fact]
    public void TwoOrigins_OfTheSameAddressWrittenDifferently_AreEqual()
    {
        RedirectOrigin.TryFrom("https://APP.example.com:443/a", out var first).Should().BeTrue();
        RedirectOrigin.TryFrom("https://app.example.com/b?c", out var second).Should().BeTrue();

        first.Should().Be(second);
    }

    [Fact]
    public void Create_KeepsThePersonTheApplicationTheOriginAndTheTimeInUtc()
    {
        RedirectOrigin.TryFrom("https://app.example.com/cb", out var origin).Should().BeTrue();
        var userId = Guid.NewGuid();
        var applicationId = Guid.NewGuid();
        var at = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Unspecified);

        var consent = DelegationConsent.Create(userId, applicationId, origin!, at);

        consent.IsError.Should().BeFalse();
        consent.Value.UserId.Should().Be(userId);
        consent.Value.ApplicationId.Should().Be(applicationId);
        consent.Value.RedirectOrigin.Should().Be("https://app.example.com");
        consent.Value.GrantedAt.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Create_WithoutAPersonOrAnApplication_IsRefused()
    {
        RedirectOrigin.TryFrom("https://app.example.com/cb", out var origin).Should().BeTrue();

        DelegationConsent.Create(Guid.Empty, Guid.NewGuid(), origin!, DateTime.UtcNow)
            .FirstError.Code.Should().Be(UserErrors.IdRequired.Code);
        DelegationConsent.Create(Guid.NewGuid(), Guid.Empty, origin!, DateTime.UtcNow)
            .FirstError.Code.Should().Be(ApplicationErrors.IdRequired.Code);
    }
}
