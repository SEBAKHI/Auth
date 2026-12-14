using System.Net;
using Auth.Shared.RateLimiting;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// T-A1 (OI-326, OI-149): what an address counts on. One key per IPv4 address and per IPv6 /64,
/// whatever form the address arrives in; a text that is not an address is <c>unknown</c>, and
/// never a key of its own.
/// </summary>
public sealed class RateLimitAddressTests
{
    private const string Prefix = "v0:";

    private static string KeyOf(string? text) => RateLimitSubject.Address(RateLimitAddress.Parse(text)).Key(Prefix);

    [Fact]
    public void Parse_AnIPv4Address_CountsOnItself()
    {
        KeyOf("203.0.113.7").Should().Be("v0:ip:203.0.113.7");
        RateLimitAddress.Parse("203.0.113.7").WideNetwork.Should().BeNull("IPv4 has no second layer");
    }

    [Fact]
    public void Parse_AnIPv4AddressInIPv6Form_CountsOnTheIPv4Address()
    {
        KeyOf("::ffff:203.0.113.7").Should().Be("v0:ip:203.0.113.7");
        RateLimitSubject.Address(RateLimitAddress.From(IPAddress.Parse("::ffff:203.0.113.7"))).Key(Prefix)
            .Should().Be("v0:ip:203.0.113.7", "a dual-stack socket states an IPv4 client this way");
        RateLimitAddress.Parse("::ffff:203.0.113.7").WideNetwork.Should().BeNull();
    }

    /// <summary>E1: a /64 taken before the IPv4 address is read would put every IPv4 client in ::/64.</summary>
    [Fact]
    public void Parse_TwoIPv4ClientsInIPv6Form_CountApart()
    {
        KeyOf("::ffff:203.0.113.7").Should().NotBe(KeyOf("::ffff:198.51.100.9"));
    }

    [Fact]
    public void Parse_TwoAddressesOfOneSlash64_ShareOneKey()
    {
        KeyOf("2001:db8:1:2::5").Should().Be("v0:ip:2001:db8:1:2::/64");
        KeyOf("2001:db8:1:2:abcd:ef01:2345:6789").Should().Be("v0:ip:2001:db8:1:2::/64");
        KeyOf("2001:DB8:1:2:0:0:0:5").Should().Be("v0:ip:2001:db8:1:2::/64", "the written form does not matter");
    }

    [Fact]
    public void Parse_TwoSlash64s_HaveTwoKeys()
    {
        KeyOf("2001:db8:1:2::5").Should().NotBe(KeyOf("2001:db8:1:3::5"));
    }

    [Theory]
    [InlineData("203.0.113.7:51234", "v0:ip:203.0.113.7")]
    [InlineData(" 203.0.113.7 ", "v0:ip:203.0.113.7")]
    [InlineData("[2001:db8:1:2::5]:443", "v0:ip:2001:db8:1:2::/64")]
    [InlineData("[2001:db8:1:2::5]", "v0:ip:2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2::5%3", "v0:ip:2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2::5%eth0", "v0:ip:2001:db8:1:2::/64")]
    [InlineData("[2001:db8:1:2::5%eth0]:443", "v0:ip:2001:db8:1:2::/64")]
    [InlineData("[::ffff:203.0.113.7]:51234", "v0:ip:203.0.113.7")]
    public void Parse_ThePortAndTheZone_DoNotChangeTheKey(string text, string key)
    {
        KeyOf(text).Should().Be(key);
    }

    /// <summary>E6: a key spelled from the raw text would hand its sender a bucket of their choosing.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-an-address")]
    [InlineData("203.0.113.7.8")]
    [InlineData("203.0.113.256")]
    [InlineData("[2001:db8::5")]
    [InlineData("2001:db8::5::7")]
    [InlineData("unknown")]
    [InlineData("v0:sub:someone")]
    [InlineData("[2001:db8::1]junk")]
    [InlineData("[2001:db8::1]:443:extra")]
    [InlineData("[2001:db8::1]:")]
    [InlineData("203.0.113.7:junk")]
    [InlineData("203.0.113.7:")]
    [InlineData("203.0.113.7%eth0")]
    public void Parse_ATextThatIsNotAnAddress_IsUnknown(string? text)
    {
        KeyOf(text).Should().Be("v0:ip:unknown");
        RateLimitAddress.Parse(text).WideNetwork.Should().BeNull();
    }

    [Fact]
    public void From_NoAddress_IsUnknown()
    {
        RateLimitAddress.From(null).Should().BeSameAs(RateLimitAddress.Unknown);
        RateLimitAddress.Unknown.Network.Should().Be("unknown");
    }

    [Fact]
    public void Parse_AnIPv6Address_NamesItsSlash48()
    {
        var address = RateLimitAddress.Parse("2001:db8:1:2::5");

        address.WideNetwork.Should().Be("2001:db8:1::/48");
        RateLimitSubject.Address(address).WideKey(Prefix).Should().Be("v0:ip48:2001:db8:1::/48");
        RateLimitAddress.Parse("2001:db8:1:ffff::5").WideNetwork.Should().Be("2001:db8:1::/48", "both /64s are in one /48");
        RateLimitAddress.Parse("2001:db8:2:2::5").WideNetwork.Should().Be("2001:db8:2::/48");
    }

    [Fact]
    public void Address_HasNoWideKey_ForIPv4OrUnknown()
    {
        RateLimitSubject.Address(RateLimitAddress.Parse("203.0.113.7")).WideKey(Prefix).Should().BeNull();
        RateLimitSubject.Address(RateLimitAddress.Unknown).WideKey(Prefix).Should().BeNull();
    }
}
