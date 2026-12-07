using Auth.Application.Features.Authentication.SignInRisk;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;

namespace Auth_API.Tests.Authentication.SignInRisk;

/// <summary>
/// S25 PR B (AD2, TS3, IP11): only a public address the gateway stated is compared with the
/// account's history. A private, shared, local or reserved address names a network inside one
/// building or one provider, and an address of another provenance was not stated by the
/// gateway: both are unknown, never "new" and never "known".
/// </summary>
/// <remarks>Deliberate break: drop <c>100.64.0.0/10</c> from the list; red.</remarks>
public class ClientNetworkClassifierTests
{
    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.1.10")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.254")]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.10.10")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.251")]
    [InlineData("255.255.255.255")]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("fdff:ffff::1")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:100.64.1.1")]
    public void ComparableAddress_ANonPublicAddress_IsNotCompared(string address)
    {
        ClientNetworkClassifier.ComparableAddress(address, ClientAddressProvenance.Gateway).Should().BeNull();
    }

    [Theory]
    [InlineData("198.51.100.7", "198.51.100.7")]
    [InlineData("100.63.255.255", "100.63.255.255")]
    [InlineData("100.128.0.1", "100.128.0.1")]
    [InlineData("172.32.0.1", "172.32.0.1")]
    [InlineData("::ffff:198.51.100.7", "198.51.100.7")]
    [InlineData("2001:db8::7", "2001:db8::7")]
    [InlineData(" 198.51.100.7 ", "198.51.100.7")]
    public void ComparableAddress_APublicAddressTheGatewayStated_IsCompared(string address, string expected)
    {
        ClientNetworkClassifier.ComparableAddress(address, ClientAddressProvenance.Gateway)!.ToString().Should().Be(expected);
    }

    [Fact]
    public void ComparableAddress_APublicAddressFromTheSocket_IsNotCompared()
    {
        ClientNetworkClassifier.ComparableAddress("198.51.100.7", ClientAddressProvenance.Socket).Should().BeNull(
            "an address the gateway did not state earns no comparison (IP11)");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("198.51.100.7, 203.0.113.1")]
    [InlineData("not-an-address-at-all-and-forty-five-chars-x")]
    public void PublicAddress_AStoredValueThatDoesNotParse_IsSkipped(string? stored)
    {
        ClientNetworkClassifier.PublicAddress(stored).Should().BeNull();
    }

    [Theory]
    [InlineData("198.51.100.7", "198.51.100.7", ClientAddressProvenance.Gateway)]
    [InlineData("198.51.100.7", "203.0.113.9", ClientAddressProvenance.Socket)]
    [InlineData("198.51.100.7", null, ClientAddressProvenance.Socket)]
    [InlineData(null, "198.51.100.7", ClientAddressProvenance.Socket)]
    public void ProvenanceOf_AnAddressThatDiffersFromTheRequests_IsSocket(
        string? requestAddress, string? reported, ClientAddressProvenance expected)
    {
        new ClientAddress(requestAddress, ClientAddressProvenance.Gateway).ProvenanceOf(reported).Should().Be(expected,
            "a caller that passes another address than the request's never gets the gateway's word for it");
    }
}
