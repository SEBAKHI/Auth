using System.Net;
using System.Text.RegularExpressions;
using API_Gateway.Forwarding;
using Auth.Shared.Http;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// T2-3 of OI-332 PR 2: EdgeTrust, the proxy or CDN the API Gateway believes about the client. With no section,
/// or under None, the client is always the connection's peer. Under TrustedProxies, a connection from a known
/// network gives the last entry of the chosen header, and any other keeps its own address. Every setting outside
/// the rules refuses the start, and the proof the gateway sends is computed on the client it resolved, through
/// YARP. Deliberate breaks: trust an unknown socket, or accept a /8; red.
/// </summary>
/// <remarks>
/// T2-11 and T2-12 (decided 2026-12-19, R2-23): a CDN's ranges are shared by all its customers, so a known
/// network's client is believed only with the proof (<see cref="EdgeProof"/>) once, holding the secret, and never
/// when it is inside the proxy's networks or in a range no client has. Every other request from those networks keeps
/// its connection's address and is counted with its reason. The proof never reaches the Auth API, under either mode,
/// and TrustedProxies refuses the start without the secret. Deliberate breaks: the proof not checked; the header kept
/// in the forwarded request; the start allowed without the secret; an address from 240.0.0.0/4 believed; red.
/// </remarks>
public sealed class EdgeTrustTests
{
    private const string Proxy = "198.51.100.10";
    private const string Client = "203.0.113.7";

    /// <summary>A test's own secret, as long as the console's generator writes one.</summary>
    private const string Secret = "oi-332-edge-proof-test-secret-0123456789abc";

    private static IConfiguration Configuration(string? secret, params (string Key, string? Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings
                .Select(setting =>
                    new KeyValuePair<string, string?>($"{EdgeTrustSettings.SectionName}:{setting.Key}", setting.Value))
                .Append(new KeyValuePair<string, string?>(EdgeProof.SecretConfigurationKey, secret)))
            .Build();

    private static EdgeTrustSettings Read(params (string Key, string? Value)[] settings) =>
        EdgeTrustSettings.Read(Configuration(Secret, settings));

    private static EdgeTrustSettings Trusting(string network = "198.51.100.0/24", string? header = null) =>
        Read(("Mode", "TrustedProxies"), ("KnownNetworks:0", network), ("ClientIpHeader", header));

    private static EdgeClientReading Reading(EdgeTrustSettings settings, HttpContext context) =>
        new EdgeClientResolver(settings).Read(context);

    /// <summary>A request from <paramref name="socket"/> with the proof once, holding the secret.</summary>
    private static DefaultHttpContext Arriving(string socket, string header, params string[] values) =>
        ArrivingWithProofs(socket, [Secret], header, values);

    private static DefaultHttpContext ArrivingWithProofs(string socket, string[] proofs, string header, params string[] values)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(socket);
        if (proofs.Length > 0)
        {
            context.Request.Headers[EdgeProof.HeaderName] = proofs;
        }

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
        settings.Proof.Should().BeNull();
        Reading(settings, Arriving(Proxy, ForwardedForProof.CoveredHeaderName, Client)).Should().Be(default(EdgeClientReading));
    }

    [Fact]
    public void None_KeepsTheConnection_WhateverAHeaderSays()
    {
        var none = Read(("Mode", "None"), ("KnownNetworks:0", "198.51.100.0/24"));

        Reading(none, Arriving(Proxy, ForwardedForProof.CoveredHeaderName, Client)).Should().Be(default(EdgeClientReading),
            "networks named under None are checked, never believed, and nothing is counted");
        none.Proof.Should().BeNull("no proxy is believed under None, so its secret is not read");
    }

    [Fact]
    public void None_NeverReadsTheSecret()
    {
        var start = () => EdgeTrustSettings.Read(Configuration("short", ("Mode", "None")));

        start.Should().NotThrow("a gateway without a proxy in front has no use for the secret");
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
    public void TrustedProxies_AKnownConnectionWithTheProof_GivesTheLastEntryOfItsHeader(string[] values)
    {
        // The entry the proxy appended is the last one; everything before it is what the client wrote.
        var reading = Reading(Trusting(), Arriving(Proxy, ForwardedForProof.CoveredHeaderName, values));

        reading.Should().Be(new EdgeClientReading(IPAddress.Parse(Proxy), IPAddress.Parse(Client), null));
    }

    [Fact]
    public void TrustedProxies_AnIPv6Client_IsBelievedToo()
    {
        Reading(Trusting(), Arriving(Proxy, ForwardedForProof.CoveredHeaderName, "2001:db8::7")).Client
            .Should().Be(IPAddress.Parse("2001:db8::7"));
    }

    [Fact]
    public void TrustedProxies_ACdnHeader_IsReadWhenItIsTheChosenOne()
    {
        var cdn = Trusting(header: "CfConnectingIp");

        cdn.ClientIpHeaderName.Should().Be("CF-Connecting-IP");
        Reading(cdn, Arriving(Proxy, "CF-Connecting-IP", Client)).Client.Should().Be(IPAddress.Parse(Client));
        Reading(cdn, Arriving(Proxy, ForwardedForProof.CoveredHeaderName, Client)).Unread.Should().Be(
            EdgeClientUnread.HeaderMissing, "only the chosen header names the client");
    }

    [Fact]
    public void TrustedProxies_AnUnknownConnection_KeepsItsOwnAddress_AndIsNotCounted()
    {
        Reading(Trusting(), ArrivingWithProofs("192.0.2.10", [], ForwardedForProof.CoveredHeaderName, Client)).Should().Be(
            default(EdgeClientReading), "a caller outside the proxy's networks is the client, whatever it writes");
    }

    [Fact]
    public void TrustedProxies_AnIPv4ConnectionWrittenInIPv6Form_IsStillKnown()
    {
        Reading(Trusting(), Arriving("::ffff:" + Proxy, ForwardedForProof.CoveredHeaderName, Client)).Client
            .Should().Be(IPAddress.Parse(Client));
    }

    public static TheoryData<string, string[], EdgeClientUnread> ProofsNotBelieved => new()
    {
        { "no proof", [], EdgeClientUnread.ProofMissing },
        { "a wrong proof", ["oi-332-edge-proof-test-secret-0123456789abd"], EdgeClientUnread.ProofWrong },
        { "the proof twice", [Secret, Secret], EdgeClientUnread.ProofWrong },
        { "the proof and another", [Secret, "another"], EdgeClientUnread.ProofWrong },
        { "the proof in a list", [Secret + "," + Secret], EdgeClientUnread.ProofWrong },
        { "the proof in another case", [Secret.ToUpperInvariant()], EdgeClientUnread.ProofWrong },
        { "an empty proof", [""], EdgeClientUnread.ProofWrong },
    };

    /// <summary>T2-11: a CDN's ranges are shared by all its customers, so their connection alone proves nothing.</summary>
    [Theory]
    [MemberData(nameof(ProofsNotBelieved))]
    public void TrustedProxies_WithoutTheProofOnceHoldingTheSecret_TheClientIsNotBelieved(
        string kind, string[] proofs, EdgeClientUnread reason)
    {
        var reading = Reading(Trusting(), ArrivingWithProofs(Proxy, proofs, ForwardedForProof.CoveredHeaderName, Client));

        reading.Should().Be(new EdgeClientReading(IPAddress.Parse(Proxy), null, reason), kind);
    }

    public static TheoryData<string> UnreadableEntries => new()
    {
        "not-an-address",
        "203.0.113.7, x",
        "203.0.113.7,",
        "",
        // A zone after the address, past the longest entry a client is named in.
        "2001:db8::7%" + new string('z', 60),
    };

    [Theory]
    [MemberData(nameof(UnreadableEntries))]
    public void TrustedProxies_AnUnreadableLastEntry_KeepsTheConnection(string value)
    {
        Reading(Trusting(), Arriving(Proxy, ForwardedForProof.CoveredHeaderName, value)).Unread
            .Should().Be(EdgeClientUnread.HeaderUnreadable);
    }

    [Fact]
    public void TrustedProxies_WithoutTheHeader_KeepsTheConnection()
    {
        Reading(Trusting(), Arriving(Proxy, ForwardedForProof.CoveredHeaderName)).Unread
            .Should().Be(EdgeClientUnread.HeaderMissing);
    }

    /// <summary>
    /// Review of #234: the last entry is found from the end of the value, and an entry longer than an address can be
    /// is refused before a string of it is made, so a long header costs nothing but its own bytes.
    /// </summary>
    [Fact]
    public void TheLastEntry_IsReadWithoutSplittingTheHeader_AndALongOneIsRefusedUnmade()
    {
        var resolver = new EdgeClientResolver(Trusting());
        var longPrefix = Arriving(Proxy, ForwardedForProof.CoveredHeaderName,
            string.Join(", ", Enumerable.Repeat("198.51.100.77", 20_000)) + ", " + Client);
        var longEntry = Arriving(Proxy, ForwardedForProof.CoveredHeaderName, "198.51.100.77, " + new string('1', 200_000));
        resolver.Read(longPrefix);
        resolver.Read(longEntry);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var believed = resolver.Read(longPrefix);
        var refused = resolver.Read(longEntry);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        believed.Client.Should().Be(IPAddress.Parse(Client), "only the last entry is read, however much the client wrote before it");
        refused.Unread.Should().Be(EdgeClientUnread.HeaderUnreadable);
        allocated.Should().BeLessThan(16_384, "neither the 300,000-character list nor the 200,000-character entry is copied");
    }

    public static TheoryData<string> ReservedClients => new()
    {
        "0.0.0.0",
        "0.1.2.3",
        "127.0.0.1",
        "127.255.255.254",
        "224.0.0.1",
        "239.255.255.250",
        // The class E block, where one CDN writes its Pseudo IPv4 addresses.
        "240.0.0.1",
        "255.255.255.255",
        "::",
        "::1",
        "ff02::1",
        "::ffff:127.0.0.1",
        "::ffff:240.0.0.1",
    };

    /// <summary>T2-12: a range no client has is never the client a proxy names.</summary>
    [Theory]
    [MemberData(nameof(ReservedClients))]
    public void TrustedProxies_AClientInAReservedRange_IsNotBelieved(string client)
    {
        Reading(Trusting(), Arriving(Proxy, ForwardedForProof.CoveredHeaderName, client))
            .Should().Be(new EdgeClientReading(IPAddress.Parse(Proxy), null, EdgeClientUnread.ClientReserved));
    }

    /// <summary>
    /// Review of #234 (R2-27): an IPv6 form whose address only stands for an IPv4 one names no visitor: SIIT, the
    /// IPv4-compatible form and NAT64, from the one list the known networks are checked against too. Deliberate break:
    /// the list not consulted for clients; red.
    /// </summary>
    [Theory]
    [InlineData("::ffff:0:127.0.0.1")]
    [InlineData("::127.0.0.1")]
    [InlineData("64:ff9b::7f00:1")]
    [InlineData("64:ff9b:1::7f00:1")]
    [InlineData("::ffff:0:198.51.100.7")]
    public void TrustedProxies_AClientInAnIPv4CarryingForm_IsNotBelieved(string client)
    {
        Reading(Trusting(), Arriving(Proxy, ForwardedForProof.CoveredHeaderName, client))
            .Should().Be(new EdgeClientReading(IPAddress.Parse(Proxy), null, EdgeClientUnread.ClientReserved));
    }

    /// <summary>6to4 and Teredo addresses are clients' own, built from their IPv4 addresses: still believed.</summary>
    [Theory]
    [InlineData("2002:cb00:7107::1")]
    [InlineData("2001:0:c000:201:0:ffff:34ff:8ef8")]
    public void TrustedProxies_ASixToFourOrTeredoClient_IsBelieved(string client)
    {
        Reading(Trusting(), Arriving(Proxy, ForwardedForProof.CoveredHeaderName, client)).Client
            .Should().Be(IPAddress.Parse(client));
    }

    [Theory]
    [InlineData("198.51.100.77")]
    [InlineData("::ffff:198.51.100.77")]
    public void TrustedProxies_AClientInsideTheProxysNetworks_IsNotBelieved(string client)
    {
        Reading(Trusting(), Arriving(Proxy, ForwardedForProof.CoveredHeaderName, client))
            .Should().Be(new EdgeClientReading(IPAddress.Parse(Proxy), null, EdgeClientUnread.ClientInsideKnownNetworks),
                "the proxy names a visitor, never one of its own addresses");
    }

    /// <summary>
    /// Review of #234 (R2-25): only a holder of the secret sends the valid proof, so one from outside the known networks
    /// means a range the list misses or a leaked secret. It is never believed, and it names its network (/24 or /48);
    /// a missing or wrong proof from outside is an ordinary client, and nothing. Deliberate break: that reason never
    /// counted; red.
    /// </summary>
    [Theory]
    [InlineData("192.0.2.200", "192.0.2.0/24")]
    [InlineData("2001:db8:1:2::5", "2001:db8:1::/48")]
    [InlineData("::ffff:192.0.2.200", "192.0.2.0/24")]
    public void TrustedProxies_TheValidProofFromOutsideTheNetworks_IsNotBelieved_AndNamesItsNetwork(string socket, string network)
    {
        Reading(Trusting(), Arriving(socket, ForwardedForProof.CoveredHeaderName, Client))
            .Should().Be(new EdgeClientReading(null, null, null, IPNetwork.Parse(network)));
    }

    public static TheoryData<string[]> ProofsFromOutsideThatAreNotTheSecret => new()
    {
        Array.Empty<string>(),
        new[] { "not the secret" },
        new[] { Secret, Secret },
    };

    [Theory]
    [MemberData(nameof(ProofsFromOutsideThatAreNotTheSecret))]
    public void TrustedProxies_AMissingOrWrongProofFromOutside_IsAnOrdinaryClient(string[] proofs)
    {
        Reading(Trusting(), ArrivingWithProofs("192.0.2.200", proofs, ForwardedForProof.CoveredHeaderName, Client))
            .Should().Be(default(EdgeClientReading));
    }

    [Fact]
    public async Task TheValidProofFromOutside_IsCountedApartFromTheShare_WithTheFirstFiveNetworks()
    {
        var unread = new EdgeProxyClientUnread();
        var middleware = Middleware(Trusting(), unread);
        foreach (var socket in new[]
                 {
                     "192.0.2.200", "192.0.2.201", "203.0.113.20", "2001:db8:1:2::5", "2001:db8:2::5",
                     "2001:db8:3::5", "2001:db8:4::5",
                 })
        {
            var arriving = Arriving(socket, ForwardedForProof.CoveredHeaderName, Client);
            await middleware.InvokeAsync(arriving);
            arriving.Connection.RemoteIpAddress.Should().Be(IPAddress.Parse(socket), "never believed");
            arriving.Features.Get<EdgePeer>().Should().BeNull();
        }

        var counts = unread.TakeCounts();

        counts.Total.Should().Be(0, "the share speaks for the proxy's own requests");
        counts.ProvenFromOutside.Should().Be(7);
        counts.OutsideNetworks.Select(network => network.ToString()).Should().Equal(
            "192.0.2.0/24", "203.0.113.0/24", "2001:db8:1::/48", "2001:db8:2::/48", "2001:db8:3::/48");
        EdgeProxyClientUnread.LevelOf(counts).Should().Be(Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    /// <summary>Review of #234 (R2-36): a secret written with surrounding spaces verifies the proof sent without them.</summary>
    [Fact]
    public void ASecretConfiguredWithSurroundingSpaces_VerifiesTheProofSentWithoutThem()
    {
        var spaced = EdgeTrustSettings.Read(Configuration(
            "  " + Secret + "  ", ("Mode", "TrustedProxies"), ("KnownNetworks:0", "198.51.100.0/24")));

        Reading(spaced, Arriving(Proxy, ForwardedForProof.CoveredHeaderName, Client)).Client
            .Should().Be(IPAddress.Parse(Client));
    }

    /// <summary>Review of #234 (R2-36): the floor at its edge: 31 characters stop the start, 32 start.</summary>
    [Fact]
    public void TheSecretsFloor_Is32Characters()
    {
        EdgeTrustSettings Start(int length) => EdgeTrustSettings.Read(Configuration(
            new string('s', length), ("Mode", "TrustedProxies"), ("KnownNetworks:0", "198.51.100.0/24")));

        ((Action)(() => Start(31))).Should().Throw<InvalidOperationException>()
            .WithMessage("Refusing to start: Gateway:EdgeSecret holds fewer than 32 characters*");
        Start(32).Proof.Should().NotBeNull();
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
        // Review of #234: the refusal names the range it overlaps.
        { "SIIT", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "::ffff:0:0:0/96")], "*overlaps ::ffff:0:0:0/96 (SIIT)*" },
        { "inside SIIT", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "::ffff:0:c633:6400/120")], "*overlaps ::ffff:0:0:0/96 (SIIT)*" },
        { "the IPv4-mapped form", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "::ffff:0:0/96")], "*written in the IPv4-mapped form*" },
        { "an IPv4 network in the IPv4-mapped form", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "::ffff:198.51.100.0/120")], "*written in the IPv4-mapped form*" },
        { "the IPv4-compatible form", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "::/96")], "*overlaps ::/96*" },
        { "a network that holds NAT64", [("Mode", "TrustedProxies"), ("KnownNetworks:0", "64:ff9b::/64")], "*overlaps 64:ff9b::/96*" },
        { "a network checked under None too", [("Mode", "None"), ("KnownNetworks:0", "0.0.0.0/0")], "*wider than /16*" },
        { "a single network instead of a list", [("Mode", "TrustedProxies"), ("KnownNetworks", "198.51.100.0/24")], "*KnownNetworks is a list of networks*" },
        { "another client header", [("ClientIpHeader", "X-Real-IP")], "*ClientIpHeader must be XForwardedFor or CfConnectingIp*" },
        { "more than one proxy back", [("ForwardLimit", "2")], "*ForwardLimit must be 1*" },
        { "a setting it does not have", [("KnownProxies:0", "198.51.100.10")], "*EdgeTrust:KnownProxies is not one of its settings*" },
        // Review of #234: a value written as a section reads as no value, so as the default.
        { "the mode written as a section", [("Mode:0", "TrustedProxies")], "*EdgeTrust:Mode is one value, not a section*" },
        { "the header written as a section", [("ClientIpHeader:Name", "CfConnectingIp")], "*EdgeTrust:ClientIpHeader is one value, not a section*" },
        { "the limit written as a section", [("ForwardLimit:0", "1")], "*EdgeTrust:ForwardLimit is one value, not a section*" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void ASettingOutsideTheRules_RefusesTheStart(string kind, (string Key, string? Value)[] settings, string message)
    {
        var start = () => Read(settings);

        start.Should().Throw<InvalidOperationException>(kind).WithMessage("Refusing to start: " + message);
    }

    /// <summary>T2-11: under TrustedProxies the start needs the secret, so no request is believed without a proof.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TrustedProxies_WithoutTheSecret_RefusesTheStart(string? secret)
    {
        var start = () => EdgeTrustSettings.Read(
            Configuration(secret, ("Mode", "TrustedProxies"), ("KnownNetworks:0", "198.51.100.0/24")));

        start.Should().Throw<InvalidOperationException>().WithMessage(
            "Refusing to start: EdgeTrust:Mode is TrustedProxies, but Gateway:EdgeSecret is not set*X-Edge-Proof*");
    }

    [Fact]
    public void TrustedProxies_AShortSecret_RefusesTheStart_WithoutItsValue()
    {
        var start = () => EdgeTrustSettings.Read(
            Configuration("a-short-edge-secret", ("Mode", "TrustedProxies"), ("KnownNetworks:0", "198.51.100.0/24")));

        start.Should().Throw<InvalidOperationException>()
            .WithMessage("Refusing to start: Gateway:EdgeSecret holds fewer than 32 characters*")
            .Which.Message.Should().NotContain("a-short-edge-secret", "a refusal names the setting, never its value");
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

    private static EdgeClientMiddleware Middleware(EdgeTrustSettings settings, EdgeProxyClientUnread? unread = null) =>
        new(_ => Task.CompletedTask, new EdgeClientResolver(settings), unread ?? new EdgeProxyClientUnread());

    [Fact]
    public async Task TheProof_IsComputedOnTheResolvedClient_AndTheEdgeProofStopsAtTheGateway_ThroughYarp()
    {
        var arriving = Arriving(Proxy, ForwardedForProof.CoveredHeaderName, "198.51.100.77, " + Client);
        await Middleware(Trusting()).InvokeAsync(arriving);

        var outgoing = await GatewayForwarding.ForwardThroughTheGatewayAsync(arriving);

        arriving.Connection.RemoteIpAddress.Should().Be(IPAddress.Parse(Client), "every reader of the connection sees the client");
        arriving.Features.Get<EdgePeer>().Should().Be(new EdgePeer(IPAddress.Parse(Proxy)), "the request log names the proxy too");
        outgoing.Headers.GetValues(ForwardedForProof.CoveredHeaderName).Should().Equal([Client]);
        outgoing.Headers.GetValues(ForwardedForProof.HeaderName).Should().Equal([GatewayForwarding.KnownAnswerProof(Client)]);
        outgoing.Headers.Contains(EdgeProof.HeaderName).Should().BeFalse("the secret never reaches the Auth API");
    }

    /// <summary>
    /// The edge step of each mode, as the gateway registers it (<see cref="EdgeTrustPipeline"/>), then the forwarding.
    /// </summary>
    private static RequestDelegate EdgePipeline(EdgeTrustSettings settings, RequestDelegate forward)
    {
        var services = new ServiceCollection()
            .AddSingleton(settings)
            .AddSingleton<EdgeClientResolver>()
            .AddSingleton<EdgeProxyClientUnread>()
            .AddSingleton<ForwardedHeadersSeen>()
            .BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        app.UseEdgeTrust(settings);
        app.Run(forward);
        return app.Build();
    }

    /// <summary>
    /// Review of #234 (R2-36): the pipeline as registered under None, no EdgeClientMiddleware in it, still removes a
    /// caller's proof: the transforms alone stand between a caller and the Auth API. Deliberate break: the strip moved
    /// into the TrustedProxies branch; red.
    /// </summary>
    [Fact]
    public async Task UnderNone_AClientsOwnEdgeProof_IsRemovedToo_ThroughYarp()
    {
        HttpRequestMessage? outgoing = null;
        var pipeline = EdgePipeline(
            Read(("Mode", "None")), async context => outgoing = await GatewayForwarding.ForwardThroughTheGatewayAsync(context));
        var arriving = Arriving("192.0.2.10", ForwardedForProof.CoveredHeaderName, Client);

        await pipeline(arriving);

        outgoing.Should().NotBeNull();
        outgoing!.Headers.Contains(EdgeProof.HeaderName).Should().BeFalse();
        outgoing.Headers.GetValues(ForwardedForProof.CoveredHeaderName).Should().Equal(["192.0.2.10"]);
    }

    [Fact]
    public async Task TheEdgeStep_IsTheModesOwn()
    {
        var trusted = Arriving(Proxy, ForwardedForProof.CoveredHeaderName, Client);
        var none = Arriving(Proxy, ForwardedForProof.CoveredHeaderName, Client);

        await EdgePipeline(Trusting(), _ => Task.CompletedTask)(trusted);
        await EdgePipeline(Read(("Mode", "None")), _ => Task.CompletedTask)(none);

        trusted.Connection.RemoteIpAddress.Should().Be(IPAddress.Parse(Client), "TrustedProxies believes the known proxy");
        none.Connection.RemoteIpAddress.Should().Be(IPAddress.Parse(Proxy), "None believes no proxy");
    }

    [Fact]
    public async Task AnUnknownConnection_IsForwardedAsItself_ThroughYarp()
    {
        var arriving = Arriving("192.0.2.10", ForwardedForProof.CoveredHeaderName, Client);
        await Middleware(Trusting()).InvokeAsync(arriving);

        var outgoing = await GatewayForwarding.ForwardThroughTheGatewayAsync(arriving);

        arriving.Features.Get<EdgePeer>().Should().BeNull();
        outgoing.Headers.GetValues(ForwardedForProof.CoveredHeaderName).Should().Equal(["192.0.2.10"]);
        outgoing.Headers.GetValues(ForwardedForProof.HeaderName).Should().Equal([GatewayForwarding.KnownAnswerProof("192.0.2.10")]);
    }

    [Fact]
    public async Task ARequestWithoutTheProof_IsForwardedOnTheProxysAddress_AndCounted()
    {
        var unread = new EdgeProxyClientUnread();
        var arriving = ArrivingWithProofs(Proxy, [], ForwardedForProof.CoveredHeaderName, Client);
        await Middleware(Trusting(), unread).InvokeAsync(arriving);

        var outgoing = await GatewayForwarding.ForwardThroughTheGatewayAsync(arriving);

        arriving.Connection.RemoteIpAddress.Should().Be(IPAddress.Parse(Proxy));
        outgoing.Headers.GetValues(ForwardedForProof.CoveredHeaderName).Should().Equal([Proxy]);
        unread.TakeCounts().Unread[EdgeClientUnread.ProofMissing].Should().Be(1);
    }

    [Fact]
    public async Task EveryRequestFromTheProxysNetworks_IsCounted_WithWhyItsClientWasNotBelieved()
    {
        var unread = new EdgeProxyClientUnread();
        var middleware = Middleware(Trusting(), unread);
        var header = ForwardedForProof.CoveredHeaderName;
        foreach (var arriving in new[]
                 {
                     Arriving(Proxy, header, Client),
                     ArrivingWithProofs(Proxy, [], header, Client),
                     ArrivingWithProofs(Proxy, ["wrong"], header, Client),
                     Arriving(Proxy, header),
                     Arriving(Proxy, header, "not-an-address"),
                     Arriving(Proxy, header, "198.51.100.77"),
                     Arriving(Proxy, header, "240.0.0.1"),
                     Arriving("192.0.2.10", header, Client),
                 })
        {
            await middleware.InvokeAsync(arriving);
        }

        var counts = unread.TakeCounts();

        counts.Total.Should().Be(7, "the request from outside the proxy's networks is no request through the proxy");
        counts.ProvenFromOutside.Should().Be(1, "the valid proof from outside the networks is counted apart from the share");
        counts.Unread.Should().BeEquivalentTo(new Dictionary<EdgeClientUnread, long>
        {
            [EdgeClientUnread.ProofMissing] = 1,
            [EdgeClientUnread.ProofWrong] = 1,
            [EdgeClientUnread.HeaderMissing] = 1,
            [EdgeClientUnread.HeaderUnreadable] = 1,
            [EdgeClientUnread.ClientInsideKnownNetworks] = 1,
            [EdgeClientUnread.ClientReserved] = 1,
        }, "the believed request is counted in the total alone");
    }

    [Fact]
    public void TheGateway_ReadsTheSectionOnce_AndPutsTheEdgeFirst_ByItsMode()
    {
        var program = ProgramText.WithoutComments("API_Gateway");

        Regex.Matches(program, @"EdgeTrustSettings\.Read\(").Count.Should().Be(1, "read once, in its startup step");
        program.Should().MatchRegex(
            @"var app = builder\.Build\(\);\s*app\.Lifetime\.ApplicationStopped\.Register\(rateLimitWideLayer\.Dispose\);(?:\s*//[^\n]*)*\s*" +
            @"app\.UseEdgeTrust\(edgeTrust\);",
            "first in the pipeline, before the request log, the barrier, the limiter and the proxy read the connection");
    }

    /// <summary>Review of #234: the request log runs with the line that names the client and the proxy (GatewayRequestLogTests).</summary>
    [Fact]
    public void TheRequestLog_RunsWithTheGatewaysLine()
    {
        var program = ProgramText.WithoutComments("API_Gateway");

        Regex.Matches(program, @"UseSerilogRequestLogging\(").Count.Should().Be(1);
        program.Should().Contain("app.UseSerilogRequestLogging(GatewayRequestLog.Configure);");
    }
}
