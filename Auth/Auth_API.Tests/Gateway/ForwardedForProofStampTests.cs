using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using API_Gateway.Forwarding;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Shared.Http;
using Auth_API.Common;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// T2 of OI-332 PR 1: the gateway stamps the proof of the address it forwards. It signs the one
/// X-Forwarded-For value it sends, removes every proof a client sent, and sends none without a key. Deliberate
/// breaks: keep a client's proof (B2), or sign another text than the one sent (B3); red.
/// </summary>
public sealed class ForwardedForProofStampTests
{
    private const string Client = "203.0.113.7";

    /// <summary>The proof as the wire format defines it, computed here without the production helper.</summary>
    private static string KnownAnswerProof(string forwardedFor) =>
        Convert.ToBase64String(HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(GatewayForwarding.TestKey), Encoding.UTF8.GetBytes("oi-332:xff:" + forwardedFor)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The headers of the request the gateway forwards, after it set X-Forwarded-For.</summary>
    private static HttpRequestMessage Outgoing(params string[] forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "https://api.example.com/api/v1/auth/login");
        foreach (var value in forwardedFor)
        {
            request.Headers.TryAddWithoutValidation(ForwardedForProofStamp.ForwardedForHeader, value);
        }

        return request;
    }

    private static string[] Proofs(HttpRequestMessage request) =>
        request.Headers.TryGetValues(ForwardedForProof.HeaderName, out var values) ? values.ToArray() : [];

    [Fact]
    public void TheStamp_SignsTheValueTheGatewaySends()
    {
        var request = Outgoing(Client);

        ForwardedForProofStamp.Apply(request.Headers, GatewayForwarding.Proof);

        Proofs(request).Should().Equal(KnownAnswerProof(Client));
    }

    [Fact]
    public void TheApi_TakesTheAddressTheGatewayStamped()
    {
        var request = Outgoing(Client);
        ForwardedForProofStamp.Apply(request.Headers, GatewayForwarding.Proof);

        // As the request reaches the API: every header the gateway sent.
        var arriving = new DefaultHttpContext { RequestServices = GatewayForwarding.ResolverOnly() };
        foreach (var header in request.Headers)
        {
            arriving.Request.Headers[header.Key] = header.Value.ToArray();
        }

        arriving.ResolveClientAddress().Should().Be(new ClientAddress(Client, ClientAddressProvenance.Gateway));
    }

    [Fact]
    public void AProofAClientSent_IsRemoved_WithAKeyOrWithout()
    {
        var withKey = Outgoing(Client);
        withKey.Headers.TryAddWithoutValidation(ForwardedForProof.HeaderName, "a-proof-a-client-sent");
        ForwardedForProofStamp.Apply(withKey.Headers, GatewayForwarding.Proof);

        var withoutKey = Outgoing(Client);
        withoutKey.Headers.TryAddWithoutValidation(ForwardedForProof.HeaderName, KnownAnswerProof(Client));
        ForwardedForProofStamp.Apply(withoutKey.Headers, proof: null);

        Proofs(withKey).Should().Equal([KnownAnswerProof(Client)], "the gateway's proof replaces the client's");
        Proofs(withoutKey).Should().BeEmpty("a gateway without a key carries no proof at all, a client's least of all");
    }

    [Fact]
    public void WithoutAKey_NoProofIsSent()
    {
        var request = Outgoing(Client);

        ForwardedForProofStamp.Apply(request.Headers, proof: null);

        Proofs(request).Should().BeEmpty();
    }

    [Fact]
    public void WithoutExactlyOneForwardedValue_NoProofIsSent()
    {
        var none = Outgoing();
        var two = Outgoing(Client, "198.51.100.77");

        ForwardedForProofStamp.Apply(none.Headers, GatewayForwarding.Proof);
        ForwardedForProofStamp.Apply(two.Headers, GatewayForwarding.Proof);

        Proofs(none).Should().BeEmpty();
        Proofs(two).Should().BeEmpty();
    }

    [Fact]
    public void TheGateway_StampsAfterItSetsTheAddress_OnEveryRequest()
    {
        var program = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "API_Gateway", "Program.cs"));

        var set = program.IndexOf("builderContext.AddXForwardedFor(action: ForwardedTransformActions.Set);", StringComparison.Ordinal);
        var stamp = program.IndexOf("ForwardedForProofStamp.Apply(context.ProxyRequest.Headers, forwardedForProof);", StringComparison.Ordinal);

        set.Should().BePositive();
        stamp.Should().BeGreaterThan(set, "the proof signs the value the Set wrote, not the one a client sent");
        Regex.Matches(program, @"ForwardedForProofStamp\.Apply\(").Count.Should().Be(1);
    }

    /// <summary>
    /// The gateway half of "no host logs the key or a proof": the stamp has no logger, and the gateway logs
    /// neither the key nor the proof helper. The API half is in <c>ClientAddressResolverTests</c>.
    /// </summary>
    [Fact]
    public void TheGateway_NeverLogsTheKeyOrAProof()
    {
        var root = ApiSourceScan.SolutionDirectory();
        var stamp = File.ReadAllText(Path.Combine(root, "API_Gateway", "Forwarding", "ForwardedForProofStamp.cs"));
        var program = File.ReadAllText(Path.Combine(root, "API_Gateway", "Program.cs"));

        stamp.Should().NotContain("ILogger").And.NotContain("Log.");
        var calls = Regex.Matches(program, @"\b(?:Log|_?logger)\.\w+\([^;]*\);", RegexOptions.IgnoreCase);
        calls.Should().NotBeEmpty("the scan must read the gateway's log lines, or it proves nothing");
        foreach (System.Text.RegularExpressions.Match call in calls)
        {
            call.Value.Should().NotContainEquivalentOf("ForwardingKey", "the key, by name or by its configuration key")
                .And.NotContainEquivalentOf("KeyConfigurationKey")
                .And.NotContainEquivalentOf("forwardedForProof")
                .And.NotContain(".Sign(", "a proof value");
        }
    }
}
