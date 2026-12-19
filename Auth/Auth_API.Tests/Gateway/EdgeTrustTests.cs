using System.Net;
using System.Text.RegularExpressions;
using API_Gateway.Forwarding;
using Auth.Shared.Http;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// T2-3 of OI-332 PR 2: EdgeTrust, the proxy or CDN the API Gateway believes about the client. With no section,
/// or under None, the client is always the connection's peer. Under TrustedProxies, a connection from a known
/// network gives the last entry of the chosen header, and any other keeps its own address. Every setting outside
/// the rules refuses the start, and the proof the gateway sends is computed on the client it resolved, through
/// YARP. Deliberate breaks: trust an unknown socket, or accept a /8; red.
/// </summary>
public sealed class EdgeTrustTests
{
    private const string Proxy = "198.51.100.10";
    private const string Client = "203.0.113.7";

    private static EdgeTrustSettings Read(params (string Key, string? Value)[] settings) =>
        EdgeTrustSettings.Read(new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(setting =>
                new KeyValuePair<string, string?>($"{EdgeTrustSettings.SectionName}:{setting.Key}", setting.Value)))
            .Build());

    private static EdgeTrustSettings Trusting(string network = "198.51.100.0/24", string? header = null) =>
        Read(("Mode", "TrustedProxies"), ("KnownNetworks:0", network), ("ClientIpHeader", header));

    private static DefaultHttpContext Arriving(string socket, string header, params string[] values)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(socket);
        if (values.Length > 0)
        {
            context.Request.Headers[header] = values;
        }

        return context;
    }

    [Fact]
    public void WithoutTheSection_TheGatewayBelievesNoProxy()
    {
        var settings = EdgeTrustSettings.Read(new ConfigurationBuilder().Build());

        settings.Mode.Should().Be(EdgeTrustMode.None);
        settings.KnownNetworks.Should().BeEmpty();
        settings.ClientBehind(Arriving(Proxy, ForwardedForProof.CoveredHeaderName, Client)).Should().BeNull();
    }

    [Fact]
    public void None_KeepsTheConnection_WhateverAHeaderSays()
    {
        var none = Read(("Mode", "None"), ("KnownNetworks:0", "198.51.100.0/24"));

        none.ClientBehind(Arriving(Proxy, ForwardedForProof.CoveredHeaderName, Client)).Should().BeNull(
            "networks named under None are checked, never believed");
    }

    public static TheoryData<string[]> LastEntries => new()
    {
        new[] { "198.51.100.77, 203.0.113.7" },
        new[] { "198.51.100.77", "203.0.113.7" },
        new[] { "198.51.100.77, 203.0.113.7:51234" },
        new[] { " 203.0.113.7 " },
    };

    [Theory]
    [MemberData(nameof(LastEntries))]
    public void TrustedProxies_AKnownConnection_GivesTheLastEntryOfItsHeader(string[] values)
    {
        // The entry the proxy appended is the last one; everything before it is what the client wrote.
        Trusting().ClientBehind(Arriving(Proxy, ForwardedForProof.CoveredHeaderName, values))
            .Should().Be(IPAddress.Parse(Client));
    }

    [Fact]
    public void TrustedProxies_ACdnHeader_IsReadWhenItIsTheChosenOne()
    {
        var cdn = Trusting(header: "CfConnectingIp");

        cdn.ClientIpHeaderName.Should().Be("CF-Connecting-IP");
        cdn.ClientBehind(Arriving(Proxy, "CF-Connecting-IP", Client)).Should().Be(IPAddress.Parse(Client));
        cdn.ClientBehind(Arriving(Proxy, ForwardedForProof.CoveredHeaderName, Client)).Should().BeNull(
            "only the chosen header names the client");
    }

    [Fact]
    public void TrustedProxies_AnUnknownConnection_KeepsItsOwnAddress()
    {
        Trusting().ClientBehind(Arriving("192.0.2.10", ForwardedForProof.CoveredHeaderName, Client)).Should().BeNull(
            "a caller outside the proxy's networks is the client, whatever it writes");
    }

    [Fact]
    public void TrustedProxies_AnIPv4ConnectionWrittenInIPv6Form_IsStillKnown()
    {
        Trusting().ClientBehind(Arriving("::ffff:" + Proxy, ForwardedForProof.CoveredHeaderName, Client))
            .Should().Be(IPAddress.Parse(Client));
    }

    [Theory]
    [InlineData("not-an-address")]
    [InlineData("203.0.113.7, x")]
    [InlineData("")]
    public void TrustedProxies_AnUnreadableLastEntry_KeepsTheConnection(string value)
    {
        Trusting().ClientBehind(Arriving(Proxy, ForwardedForProof.CoveredHeaderName, value)).Should().BeNull();
    }

    // No documentation range is wider than /24, so the widths use the benchmarking range (RFC 2544).
    [Theory]
    [InlineData("198.18.0.0/16")]
    [InlineData("2001:db8::/32")]
    [InlineData("198.51.100.10/32")]
    public void TheWidestNetworkThatIsStillAProxy_IsAccepted(string network)
    {
        Trusting(network).KnownNetworks.Should().ContainSingle().Which.ToString().Should().Be(network);
    }

    public static TheoryData<string, (string Key, string? Value)[], string> Refused => new()
    {
        { "an unknown mode", [("Mode", "Off")], "EdgeTrust:Mode must be None or TrustedProxies*" },
        { "trust of every IPv4 address", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "0.0.0.0/0")], "*KnownNetworks:0 is wider than /16*" },
        { "trust of every IPv6 address", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "::/0")], "*KnownNetworks:0 is wider than /32*" },
        { "a /8", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "10.0.0.0/8")], "*wider than /16*" },
        { "a /15", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "198.18.0.0/15")], "*wider than /16*" },
        { "an IPv6 /31", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "2001:db8::/31")], "*wider than /32*" },
        { "no network at all", [("Mode", "TrustedProxies")], "*TrustedProxies, but EdgeTrust:KnownNetworks names no network*" },
        { "a network that is not one", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "proxy.example.com")], "*KnownNetworks:0 is not a network in CIDR notation*" },
        { "an address inside a network", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "198.51.100.10/24")], "*not a network in CIDR notation*" },
        // Review of #234: a zero-padded octet is octal to the parser, so this would be read as another network.
        { "a zero-padded octet", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "198.051.100.0/24")], "*not a network in CIDR notation*" },
        { "an IPv4 network in a legacy form", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "198.51.25600/24")], "*not a network in CIDR notation*" },
        // Review of #234: IPv6 ranges that carry the IPv4 internet, narrow as they look.
        { "NAT64", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "64:ff9b::/96")], "*overlaps 64:ff9b::/96*" },
        { "local NAT64", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "64:ff9b:1::/64")], "*overlaps 64:ff9b:1::/48*" },
        { "Teredo", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "2001::/32")], "*overlaps 2001::/32*" },
        { "inside 6to4", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "2002:c633:6400::/40")], "*overlaps 2002::/16*" },
        { "the IPv4-mapped form", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "::ffff:0:0/96")], "*written in the IPv4-mapped form*" },
        { "an IPv4 network in the IPv4-mapped form", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "::ffff:198.51.100.0/120")], "*written in the IPv4-mapped form*" },
        { "the IPv4-compatible form", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "::/96")], "*overlaps ::/96*" },
        { "a network that holds NAT64", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "64:ff9b::/64")], "*overlaps 64:ff9b::/96*" },
        { "a network checked under None too", [("Mode", "None"), ("KnownNetworks:0", "0.0.0.0/0")], "*wider than /16*" },
        { "a single network instead of a list", [("Mode", "TrustedProxies"), ("KnownNetworks", "198.51.100.0/24")], "*KnownNetworks is a list of networks*" },
        { "another client header", [("ClientIpHeader", "X-Real-IP")], "*ClientIpHeader must be XForwardedFor or CfConnectingIp*" },
        { "more than one proxy back", [("ForwardLimit", "2")], "*ForwardLimit must be 1*" },
        { "a setting it does not have", [("KnownProxies:0", "198.51.100.10")], "*EdgeTrust:KnownProxies is not one of its settings*" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void ASettingOutsideTheRules_RefusesTheStart(string kind, (string Key, string? Value)[] settings, string message)
    {
        var start = () => Read(settings);

        start.Should().Throw<InvalidOperationException>(kind).WithMessage("Refusing to start: " + message);
    }

    /// <summary>Review of #234: the section written as one value would otherwise read as no section, so None.</summary>
    [Fact]
    public void TheSectionWrittenAsAValue_RefusesTheStart()
    {
        var start = () => EdgeTrustSettings.Read(new ConfigurationBuilder()
            .AddInMemoryCollection([new KeyValuePair<string, string?>(EdgeTrustSettings.SectionName, "TrustedProxies")])
            .Build());

        start.Should().Throw<InvalidOperationException>().WithMessage("Refusing to start: EdgeTrust is a section of settings*not a value*");
    }

    [Fact]
    public void ACommentInTheSection_IsNoSetting()
    {
        Read(("_comment", "explains the section"), ("Mode", "None")).Mode.Should().Be(EdgeTrustMode.None);
    }

    [Fact]
    public async Task TheProof_IsComputedOnTheResolvedClient_ThroughYarp()
    {
        var arriving = Arriving(Proxy, ForwardedForProof.CoveredHeaderName, "198.51.100.77, " + Client);
        await new EdgeClientMiddleware(_ => Task.CompletedTask, Trusting()).InvokeAsync(arriving);

        var outgoing = await GatewayForwarding.ForwardThroughTheGatewayAsync(arriving);

        arriving.Connection.RemoteIpAddress.Should().Be(IPAddress.Parse(Client), "every reader of the connection sees the client");
        outgoing.Headers.GetValues(ForwardedForProof.CoveredHeaderName).Should().Equal([Client]);
        outgoing.Headers.GetValues(ForwardedForProof.HeaderName).Should().Equal([GatewayForwarding.KnownAnswerProof(Client)]);
    }

    [Fact]
    public async Task AnUnknownConnection_IsForwardedAsItself_ThroughYarp()
    {
        var arriving = Arriving("192.0.2.10", ForwardedForProof.CoveredHeaderName, Client);
        await new EdgeClientMiddleware(_ => Task.CompletedTask, Trusting()).InvokeAsync(arriving);

        var outgoing = await GatewayForwarding.ForwardThroughTheGatewayAsync(arriving);

        outgoing.Headers.GetValues(ForwardedForProof.CoveredHeaderName).Should().Equal(["192.0.2.10"]);
        outgoing.Headers.GetValues(ForwardedForProof.HeaderName).Should().Equal([GatewayForwarding.KnownAnswerProof("192.0.2.10")]);
    }

    [Fact]
    public void TheGateway_ReadsTheSectionOnce_AndPutsTheEdgeFirst_ByItsMode()
    {
        var program = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "API_Gateway", "Program.cs"));

        Regex.Matches(program, @"EdgeTrustSettings\.Read\(").Count.Should().Be(1, "read once, in its startup step");
        program.Should().MatchRegex(
            @"var app = builder\.Build\(\);\s*app\.Lifetime\.ApplicationStopped\.Register\(rateLimitWideLayer\.Dispose\);(?:\s*//[^\n]*)*\s*" +
            @"if \(edgeTrust\.Mode == EdgeTrustMode\.TrustedProxies\)\s*\{\s*app\.UseMiddleware<EdgeClientMiddleware>\(\);\s*\}\s*" +
            @"else\s*\{\s*app\.UseMiddleware<ForwardedHeadersSeenMiddleware>\(\);\s*\}",
            "first in the pipeline, before the request log, the barrier, the limiter and the proxy read the connection");
    }
}
