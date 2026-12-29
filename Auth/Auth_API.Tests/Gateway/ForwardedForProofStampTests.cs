using System.Net;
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
using Microsoft.Extensions.DependencyInjection;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Transforms.Builder;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// T2 of OI-332 PR 1: the gateway stamps the proof of the address it forwards. It signs the one
/// X-Forwarded-For value it sends, removes every proof a client sent, and sends none without a key; and the
/// gateway's own transforms, run through YARP, send the address it observed with that proof. Deliberate
/// breaks: keep a client's proof (B2), sign another text than the one sent (B3), or stamp before the Set
/// (R2-6); red.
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
            request.Headers.TryAddWithoutValidation(ForwardedForProof.CoveredHeaderName, value);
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

    /// <summary>
    /// T2 in behaviour (review of #232, R2-6): the gateway's own request transforms, built by YARP's transform
    /// builder as the gateway builds them, on a request that carries a caller's address, a caller's proof and a
    /// caller's gateway token. One X-Forwarded-For leaves, the address the gateway observed, with the
    /// known-answer proof of it. A YARP version that ran a forwarder after the gateway's transforms, or a stamp
    /// moved before the Set, would sign a value the API never receives, and every request would land on the
    /// gateway's own address.
    /// </summary>
    [Fact]
    public async Task TheGatewaysTransforms_ThroughYarp_SendTheObservedAddress_AndItsProof()
    {
        const string gatewayToken = "a-gateway-token-of-the-tests";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddReverseProxy().AddTransforms(builderContext =>
            GatewayRequestTransforms.Add(builderContext, gatewayToken, GatewayForwarding.Proof));
        await using var provider = services.BuildServiceProvider();
        var transformer = provider.GetRequiredService<ITransformBuilder>().Build(
            new RouteConfig { RouteId = "auth-route", ClusterId = "auth-cluster", Match = new RouteMatch { Path = "/{**catch-all}" } },
            cluster: null);

        var arriving = new DefaultHttpContext();
        arriving.Connection.RemoteIpAddress = IPAddress.Parse(Client);
        arriving.Request.Method = HttpMethods.Post;
        arriving.Request.Scheme = "https";
        arriving.Request.Host = new HostString("gateway.example.com");
        arriving.Request.Path = "/api/v1/auth/login";
        // What a caller sends to choose its address: the header, a proof of it, and a token of its own.
        arriving.Request.Headers[ForwardedForProof.CoveredHeaderName] = "198.51.100.77";
        arriving.Request.Headers[ForwardedForProof.HeaderName] = KnownAnswerProof("198.51.100.77");
        arriving.Request.Headers["X-Gateway-Token"] = "a-token-a-caller-sent";
        var outgoing = new HttpRequestMessage(HttpMethod.Post, "https://api.example.com/api/v1/auth/login");

        await transformer.TransformRequestAsync(arriving, outgoing, "https://api.example.com", CancellationToken.None);

        outgoing.Headers.GetValues(ForwardedForProof.CoveredHeaderName).Should().Equal([Client], "the address the gateway observed, alone");
        Proofs(outgoing).Should().Equal([KnownAnswerProof(Client)], "the proof of the value the API receives");
        outgoing.Headers.GetValues("X-Gateway-Token").Should().Equal([gatewayToken], "the caller's token is removed, not appended to");
    }

    /// <summary>
    /// T2-4 of OI-332 PR 2, through YARP: no other header that names a client reaches the forwarded request, whatever
    /// the caller sent. Deliberate break: one of the five kept; red.
    /// </summary>
    [Fact]
    public async Task TheGatewaysTransforms_ThroughYarp_RemoveEveryOtherHeaderThatNamesAClient()
    {
        var arriving = new DefaultHttpContext();
        arriving.Connection.RemoteIpAddress = IPAddress.Parse(Client);
        string[] named = ["X-Real-IP", "CF-Connecting-IP", "True-Client-IP", "Forwarded", "X-Forwarded-Prefix"];
        foreach (var header in named)
        {
            arriving.Request.Headers[header] = header == "Forwarded" ? "for=198.51.100.77" : "198.51.100.77";
        }

        var outgoing = await GatewayForwarding.ForwardThroughTheGatewayAsync(arriving);

        GatewayRequestTransforms.RemovedClientHeaders.Should().BeEquivalentTo(named);
        named.Should().OnlyContain(header => !outgoing.Headers.Contains(header), "the caller's values never reach the API");
        outgoing.Headers.GetValues(ForwardedForProof.CoveredHeaderName).Should().Equal([Client], "the one header that names the client");
    }

    [Fact]
    public void TheGateway_GivesEveryRouteTheseTransforms_AndNoOther()
    {
        // What the test above runs is what the gateway runs: Program.cs adds the one method, and no transform of its own.
        var program = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "API_Gateway", "Program.cs"));

        Regex.Matches(program, @"\.AddTransforms\(").Count.Should().Be(1);
        program.Should().Contain(
            ".AddTransforms(builderContext => GatewayRequestTransforms.Add(builderContext, gatewayToken, forwardedForProof));");
        program.Should().NotContain("AddRequestTransform").And.NotContain("AddXForwarded").And.NotContain("ForwardedForProofStamp");
    }

    [Fact]
    public void TheTests_RunTheYarpVersionTheGatewayShips()
    {
        // The test project references YARP for the tests that run the gateway's transforms and its routes through it
        // (R2-6, S14): the version the gateway pins, so what they check is what the deployed gateway runs. A later
        // upgrade moves both, or this fails.
        var root = ApiSourceScan.SolutionDirectory();
        static string YarpVersion(string project)
        {
            var references = Regex.Matches(File.ReadAllText(project),
                @"<PackageReference\s+Include=""Yarp\.ReverseProxy""\s+Version=""(?<version>[^""]+)""");
            references.Should().ContainSingle($"{Path.GetFileName(project)} references YARP once");
            return references[0].Groups["version"].Value;
        }

        YarpVersion(Path.Combine(root, "Auth_API.Tests", "Auth_API.Tests.csproj"))
            .Should().Be(YarpVersion(Path.Combine(root, "API_Gateway", "API_Gateway.csproj")));
    }

    /// <summary>
    /// The gateway half of "no host logs the key or a proof", a source guard over every C# file of the gateway
    /// (review of #232, R2-10): the stamp has no logger, and no log call anywhere in the gateway names the key,
    /// its configuration key or the proof helper, or writes a proof. The API half, which reads the lines the
    /// resolver writes, is in <c>ClientAddressResolverTests</c>.
    /// </summary>
    [Fact]
    public void TheGateway_NeverLogsTheKeyOrAProof()
    {
        var root = ApiSourceScan.SolutionDirectory();
        var files = Directory.EnumerateFiles(Path.Combine(root, "API_Gateway"), "*.cs", SearchOption.AllDirectories)
            .Where(file => ApiSourceScan.IsProductionPath(Path.GetRelativePath(root, file), []))
            .ToList();
        var stamp = File.ReadAllText(files.Single(file => Path.GetFileName(file) == "ForwardedForProofStamp.cs"));

        stamp.Should().NotContain("ILogger").And.NotContain("Log.");
        // A call on anything named ...Log or ...Logger: Log.Warning, _logger.LogWarning, RateLimitRejectionLog.Write.
        var calls = files
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), @"\b\w*(?:Log|Logger)\.\w+\([^;]*\);", RegexOptions.IgnoreCase)
                .Select(call => (File: Path.GetFileName(file), Call: call.Value)))
            .ToList();
        calls.Select(call => call.File).Distinct().Should().HaveCountGreaterThan(1,
            "the scan must read the log lines of every gateway file, not one, or it proves nothing");
        foreach (var (name, call) in calls)
        {
            call.Should().NotContainEquivalentOf("ForwardingKey", $"{name}: the key, by name or by its configuration key")
                .And.NotContainEquivalentOf("KeyConfigurationKey")
                .And.NotContainEquivalentOf("forwardedForProof")
                .And.NotContain(".Sign(", "a proof value")
                .And.NotContain("ForwardedForProof.HeaderName", "the proof header, whose value is a proof");
        }
    }
}
