using System.Net;
using System.Security.Cryptography;
using System.Text;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Infrastructure.Security;
using Auth.Shared.Http;
using Auth_API.Common;
using Auth_API.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Common;

/// <summary>
/// T1 of OI-332 PR 1: the one client-address resolver. A forwarded address counts only with the gateway's
/// proof under the forwarding key; everything else is the connection's own address. Deliberate breaks:
/// believe X-Forwarded-For without a proof (B1), or prove another text than the header value (B3); red.
/// </summary>
public sealed class ClientAddressResolverTests
{
    // The base64 of the 32 bytes 32 to 63: a key both hosts would start with.
    private const string Key = "ICEiIyQlJicoKSorLC0uLzAxMjM0NTY3ODk6Ozw9Pj8=";
    private const string Socket = "198.51.100.9";
    private const string Client = "203.0.113.7";

    private readonly CapturingLogger<ClientAddressResolver> _log = new();
    private readonly AdjustableTimeProvider _clock = new();

    private ClientAddressResolver Resolver(ForwardedForTrust trust = ForwardedForTrust.GatewayProof, string? key = Key) =>
        new(ForwardedForProof.FromKey(key), trust, _log, _clock, new GatewayProofCounter(_clock));

    /// <summary>The proof as the wire format defines it, computed here without the production helper.</summary>
    private static string KnownAnswerProof(string forwardedFor, string key = Key) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes("oi-332:xff:" + forwardedFor)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>A request; by default one the gateway check verified as the gateway's (R2-24).</summary>
    private static DefaultHttpContext Request(
        string[]? forwardedFor = null, string[]? proofs = null, string? socket = Socket, bool fromTheGateway = true)
    {
        var context = new DefaultHttpContext();
        if (fromTheGateway)
        {
            context.Features.Set(GatewayTokenVerified.Instance);
        }

        if (socket is not null)
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(socket);
        }

        if (forwardedFor is not null)
        {
            context.Request.Headers[ForwardedForProof.CoveredHeaderName] = forwardedFor;
        }

        if (proofs is not null)
        {
            context.Request.Headers[ForwardedForProof.HeaderName] = proofs;
        }

        return context;
    }

    private static DefaultHttpContext Proven(string forwardedFor, string? socket = Socket) =>
        Request([forwardedFor], [KnownAnswerProof(forwardedFor)], socket);

    private IReadOnlyList<CapturedLogEntry> Warnings => _log.Entries.Where(entry => entry.Level == LogLevel.Warning).ToList();

    [Fact]
    public void Sign_WritesTheWireFormat_TheGatewayAndTheApiShare()
    {
        ForwardedForProof.FromKey(Key)!.Sign(Client).Should().Be(KnownAnswerProof(Client),
            "the gateway and the API are deployed apart: the proof is HMAC-SHA256 over \"oi-332:xff:\" and the value, base64url");
    }

    /// <summary>
    /// OI-332 PR 2: the development probes sign an address as the gateway does
    /// (<c>Tools/probes/forwarded-for-proof.mjs</c>); this vector is pinned in their test too, so a change of the
    /// wire format on either side is red. The key is a test key, the bytes 0 to 31.
    /// </summary>
    [Fact]
    public void Sign_MatchesTheVectorTheProbesArePinnedTo()
    {
        ForwardedForProof.FromKey("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=")!.Sign("198.51.100.20")
            .Should().Be("2tdLlrE_y80DaEpgTdbHg3r46hukIdD3Xiv7Id95g6Y");
    }

    [Fact]
    public void Resolve_AValidProof_GivesTheForwardedAddress_FromTheGateway()
    {
        Resolver().Resolve(Proven(Client)).Should().Be(new ClientAddress(Client, ClientAddressProvenance.Gateway));
        Warnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("203.0.113.7:51234", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("[2001:db8::7]:443", "2001:db8::7")]
    [InlineData("2001:db8::7%eth0", "2001:db8::7")]
    [InlineData("  203.0.113.7  ", "203.0.113.7")]
    public void Resolve_AProvenAddress_IsCanonical(string forwardedFor, string canonical)
    {
        Resolver().Resolve(Proven(forwardedFor)).Should().Be(new ClientAddress(canonical, ClientAddressProvenance.Gateway));
    }

    public static TheoryData<string, string[]?, string[]?> UnprovenRequests => new()
    {
        { "no proof", [Client], null },
        { "a proof of another value", [Client], [KnownAnswerProof("198.51.100.77")] },
        { "a proof under another key", [Client], [KnownAnswerProof(Client, "another-key")] },
        { "the proof twice", [Client], [KnownAnswerProof(Client), KnownAnswerProof(Client)] },
        { "the header twice", [Client, "198.51.100.77"], [KnownAnswerProof(Client)] },
        { "a proof that is not base64url", [Client], ["not a proof"] },
        { "an empty proof", [Client], [""] },
        { "a proof and no header", null, [KnownAnswerProof(Client)] },
    };

    [Theory]
    [MemberData(nameof(UnprovenRequests))]
    public void Resolve_WithoutAValidProof_IsTheSocket_AndTheHeaderIsIgnored(string kind, string[]? forwardedFor, string[]? proofs)
    {
        Resolver().Resolve(Request(forwardedFor, proofs)).Should().Be(new ClientAddress(Socket, ClientAddressProvenance.Socket), kind);
    }

    [Fact]
    public void Resolve_TheSocket_IsCanonicalToo()
    {
        Resolver().Resolve(Request(socket: "::ffff:198.51.100.9")).Should().Be(new ClientAddress(Socket, ClientAddressProvenance.Socket));
        Resolver().Resolve(Request(socket: null)).Should().Be(new ClientAddress(null, ClientAddressProvenance.Socket),
            "no address is no address, never the empty string");
    }

    [Theory]
    [InlineData("203.0.113.7, 198.51.100.24")]
    [InlineData(", 203.0.113.7")]
    [InlineData(", x")]
    // A list whose first entry reads as one address once its zone is cut: only the comma rule refuses it.
    [InlineData("2001:db8::1%eth0, 203.0.113.7")]
    [InlineData("not-an-address")]
    public void Resolve_AProvenValueThatIsNotOneAddress_IsTheSocket(string forwardedFor)
    {
        Resolver().Resolve(Proven(forwardedFor)).Should().Be(new ClientAddress(Socket, ClientAddressProvenance.Socket));
    }

    [Fact]
    public void Resolve_TheLengthRule_CountsTheTrimmedText()
    {
        // IP3 rule 4: trim, then at most 64 characters. The spaces around an address are not part of it.
        var padded = new string(' ', 60) + Client + new string(' ', 10);
        padded.Length.Should().BeGreaterThan(ClientAddressText.MaxInputLength);

        Resolver().Resolve(Proven(padded)).Should().Be(new ClientAddress(Client, ClientAddressProvenance.Gateway));
    }

    [Fact]
    public void Resolve_SixtyFiveCharacters_IsTheSocket()
    {
        // An address made long by its zone: read without the length rule, it would be 2001:db8::1.
        var tooLong = "2001:db8::1%" + new string('a', 53);
        tooLong.Length.Should().Be(65);

        Resolver().Resolve(Proven(tooLong)).Should().Be(new ClientAddress(Socket, ClientAddressProvenance.Socket));
    }

    [Fact]
    public void UnreadableProvenValues_WriteOneWarningPerInterval_WithTheirCount()
    {
        var resolver = Resolver();
        foreach (var forwardedFor in new[] { "a, b", ", x", new string('7', 65) })
        {
            resolver.Resolve(Proven(forwardedFor));
        }

        Warnings.Should().ContainSingle("three requests inside one interval are one line")
            .Which.Message.Should().StartWith("1 request(s)").And.Contain("not one client address");

        _clock.Advance(ClientAddressResolver.WarningInterval);
        resolver.Resolve(Proven("a, b"));

        Warnings.Should().HaveCount(2);
        Warnings[1].Message.Should().StartWith("3 request(s)", "the two held back and this one");
    }

    [Fact]
    public void AProofThatDoesNotVerify_WritesItsOwnWarning_NamingItsThreeCauses_AndNotTheAddressOne()
    {
        var resolver = Resolver();
        resolver.Resolve(Request([Client], [KnownAnswerProof(Client, "another-key")]));
        resolver.Resolve(Request(["a, b"], ["forged"]));

        Warnings.Should().ContainSingle()
            .Which.Message.Should().Contain("does not verify")
            .And.Contain("different forwarding keys")
            .And.Contain("appends to X-Forwarded-For")
            .And.Contain("reaches this API directly")
            .And.NotContain("not one client address");
    }

    [Fact]
    public void AProvenValueThatIsNotOneAddress_BlamesWhatTheGatewaySends_NotARewrite()
    {
        // A valid proof means the value arrived as the gateway signed it: a rewrite on the way would have
        // failed the proof, and lands in the other warning.
        Resolver().Resolve(Proven("203.0.113.7, 198.51.100.24"));

        Warnings.Should().ContainSingle()
            .Which.Message.Should().Contain("not one client address")
            .And.Contain("gateway signs the value it sends")
            .And.Contain("must set the one address it observed")
            .And.NotContainEquivalentOf("rewrite");
    }

    /// <summary>
    /// Review of #234 (R2-34): the warning blames the two hosts' keys, so like the share it hears only the requests the
    /// gateway check verified: a junk proof sent directly to an exempt path writes nothing, and a failing one on a
    /// verified request writes the warning. Deliberate break: the warning counted without the mark; red.
    /// </summary>
    [Fact]
    public void AFailingProof_IsWarnedAbout_OnlyOnARequestTheGatewayCheckVerified()
    {
        var resolver = Resolver();

        resolver.Resolve(Request([Client], ["a caller's own proof"], fromTheGateway: false));
        Warnings.Should().BeEmpty("a caller on an exempt path cannot raise the warning about the hosts' keys");

        resolver.Resolve(Request([Client], ["not the gateway's proof"]));
        Warnings.Should().ContainSingle().Which.Message.Should().Contain("does not verify");
    }

    [Fact]
    public void NoProofAtAll_WritesNoWarning()
    {
        Resolver().Resolve(Request([Client]));

        Warnings.Should().BeEmpty("a request that never claimed the gateway is an ordinary direct request");
    }

    [Fact]
    public void Legacy_TakesTheFirstEntryAStatement_Unverified()
    {
        var resolver = Resolver(ForwardedForTrust.Legacy);

        resolver.Resolve(Request(["203.0.113.7:51234, 198.51.100.24"]))
            .Should().Be(new ClientAddress(Client, ClientAddressProvenance.Unverified));
        resolver.Resolve(Request(["not-an-address, 203.0.113.7"]))
            .Should().Be(new ClientAddress(Socket, ClientAddressProvenance.Socket), "an entry that is not an address is no statement");
        resolver.Resolve(Proven(Client))
            .Should().Be(new ClientAddress(Client, ClientAddressProvenance.Gateway), "a proven address stays the gateway's");
        resolver.Resolve(Proven("2001:db8::1%eth0, 203.0.113.7"))
            .Should().Be(new ClientAddress(Socket, ClientAddressProvenance.Socket),
                "a proven list is no address under Legacy either: it never falls back to its first entry");
    }

    [Fact]
    public void WithoutAKey_EveryRequestIsTheSocket()
    {
        var resolver = Resolver(key: null);

        resolver.Resolve(Proven(Client)).Should().Be(new ClientAddress(Socket, ClientAddressProvenance.Socket));
        Resolver(key: "   ").Resolve(Proven(Client)).Should().Be(new ClientAddress(Socket, ClientAddressProvenance.Socket),
            "a blank key is no key");
    }

    [Fact]
    public void Resolve_ComputesOncePerRequest()
    {
        var resolver = Resolver();
        var context = Proven(Client);

        var first = resolver.Resolve(context);
        context.Request.Headers[ForwardedForProof.CoveredHeaderName] = "198.51.100.77";

        resolver.Resolve(context).Should().Be(first, "every reader of one request sees the one address");
    }

    /// <summary>
    /// How Program.cs builds the one resolver: over the forwarding key and the trust it read at startup. A
    /// resolver built without the key would count every request the gateway forwards on the gateway's own
    /// address, and every test above builds its own.
    /// </summary>
    [Fact]
    public void Program_BuildsTheOneResolver_OverTheKeyAndTheTrustReadAtStartup()
    {
        var program = File.ReadAllText(Path.Combine(
            Auth_API.Tests.Infrastructure.ApiSourceScan.SolutionDirectory(), "Auth_API", "Program.cs"));

        program.Should().MatchRegex(
            @"StartupStep\.Run\(\s*""forwarded-for trust"",\s*\(\) => forwardedForTrust = ForwardedForTrustSetting\.Read\(builder\.Configuration, Log\.Logger\)\);");
        program.Should().MatchRegex(
            @"StartupStep\.Run\(\s*""forwarding-key check"",\s*" +
            @"\(\) => forwardedForProof = ForwardedForProof\.FromKey\(builder\.Configuration\[ForwardedForProof\.KeyConfigurationKey\]\)\);\s*" +
            @"builder\.Services\.AddSingleton<IClientAddressResolver>\(sp => new ClientAddressResolver\(\s*forwardedForProof,\s*forwardedForTrust,");
        System.Text.RegularExpressions.Regex.Matches(program, @"new ClientAddressResolver\(").Count.Should().Be(1);
        System.Text.RegularExpressions.Regex.Matches(program, @"ForwardedForProof\.FromKey\(").Count.Should().Be(1);
        program.IndexOf("\"forwarding-key check\"", StringComparison.Ordinal)
            .Should().BeGreaterThan(program.IndexOf("\"forwarding-key top-up\"", StringComparison.Ordinal),
                "the key is read after the top-up wrote it");
    }

    [Fact]
    public void NoLogLine_EverCarriesTheKey_AProof_OrAHeaderValue()
    {
        var resolver = Resolver();
        var proofs = new List<string>();
        var values = new[] { Client, "198.51.100.1, 198.51.100.2", "203.0.113.99" };
        foreach (var value in values)
        {
            var proof = KnownAnswerProof(value);
            proofs.Add(proof);
            resolver.Resolve(Request([value], [proof]));
            resolver.Resolve(Request([value], [KnownAnswerProof(value, "another-key")]));
            _clock.Advance(ClientAddressResolver.WarningInterval);
        }

        _log.Entries.Should().NotBeEmpty("the check below must read lines");
        var written = string.Join("\n", _log.Entries.SelectMany(entry => entry.Values.Prepend(entry.Message)));
        written.Should().NotContain(Key);
        foreach (var secret in proofs.Append(KnownAnswerProof(Client, "another-key")).Concat(values))
        {
            written.Should().NotContain(secret);
        }
    }
}
