using System.Text.RegularExpressions;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.Authentication.SignInRisk;

/// <summary>
/// One source for the client address (OI-332 T3, which widened S25's guard of the socket address, AD2,
/// D-210-2). Every limit counted per network, every sign-in attempt and every audit row reads the address
/// from the resolver, and the resolver alone reads the socket or a forwarded header. A stored sign-in row
/// records no provenance, so a second reader would put an address nobody proved into later baselines.
/// </summary>
/// <remarks>
/// <para>
/// Scanned: the production code of Auth_API, Auth.Application, Auth.Infrastructure and Auth.Shared, comments
/// removed. A read is any mention: the socket by member or by pattern, the server variable that carries it, a
/// forwarded header by its name or by an identifier that names it, and the framework middleware that would
/// rewrite the connection's address from a header (review of #232). Allowed: the resolver (one socket read, the
/// two headers of the proof, and the two warnings that name them), the proof's own definition of those two
/// names, shared by both hosts, the two lines of <c>GatewayTokenValidationMiddleware</c> that log a refused
/// request, which never reach a sign-in, and the API's one <c>UseForwardedHeaders</c>, which takes
/// <c>XForwardedProto</c> alone (<c>ApiForwardedHeadersGuardTests</c>). Counted per file, by its path.
/// </para>
/// <para>
/// Deliberate breaks: read <c>HttpContext.Connection.RemoteIpAddress</c> in <c>AuthController</c>, or read
/// <c>Request.Headers[ForwardedForProof.CoveredHeaderName]</c> there → red.
/// </para>
/// <para>
/// And one reader of the address text a request states (review of #232, R2-14): every parse of an address
/// from text in all production code is listed by file, and <c>ClientAddressText</c> alone reads one as a header
/// or a socket states it; every limit reads through it. Deliberate break: <c>RateLimitAddress.Parse</c>'s
/// former copy of the rules back → red.
/// </para>
/// </remarks>
public class SocketAddressReadGuardTests
{
    private static readonly string[] Projects = ["Auth_API", "Auth.Application", "Auth.Infrastructure", "Auth.Shared"];

    /// <summary>What counts as reading a client address; header names compare ignoring case.</summary>
    private static readonly (string Name, Regex Pattern)[] Reads =
    [
        // The socket: .RemoteIpAddress, and a pattern such as { RemoteIpAddress: var address }.
        ("RemoteIpAddress", new Regex(@"\bRemoteIpAddress\b")),
        // The server variable IIS hands over with the same address.
        ("REMOTE_ADDR", new Regex("REMOTE_ADDR", RegexOptions.IgnoreCase)),
        // A forwarded header by its name.
        ("X-Forwarded-For", new Regex("X-Forwarded-For", RegexOptions.IgnoreCase)),
        ("X-Real-IP", new Regex("X-Real-IP", RegexOptions.IgnoreCase)),
        ("CF-Connecting-IP", new Regex("CF-Connecting-IP", RegexOptions.IgnoreCase)),
        ("True-Client-IP", new Regex("True-Client-IP", RegexOptions.IgnoreCase)),
        ("\"Forwarded\"", new Regex("\"Forwarded\"", RegexOptions.IgnoreCase)),
        ("X-Gateway-Forwarded-For-Proof", new Regex("X-Gateway-Forwarded-For-Proof", RegexOptions.IgnoreCase)),
        // ...or by an identifier that names it: the framework's (ForwardedHeadersDefaults.XForwardedForHeaderName,
        // ForwardedHeaders.XForwardedFor, HeaderNames.XForwardedFor), and the proof's two.
        ("XForwardedFor", new Regex("XForwardedFor")),
        ("ForwardedHeaders.All", new Regex(@"\bForwardedHeaders\.All\b")),
        ("CoveredHeaderName", new Regex(@"\bCoveredHeaderName\b")),
        ("ForwardedForProof.HeaderName", new Regex(@"\bForwardedForProof\.HeaderName\b")),
        // The framework middleware that sets the connection's address from a forwarded header.
        ("UseForwardedHeaders", new Regex(@"\bUseForwardedHeaders\b")),
        ("ForwardedHeadersOptions", new Regex(@"\bForwardedHeadersOptions\b")),
    ];

    private static readonly Dictionary<string, int> AllowedReads = new()
    {
        // The resolver: its socket fallback, the two headers of the proof, and the two warnings that name them.
        ["Auth_API/Common/ClientAddressResolver.cs RemoteIpAddress"] = 1,
        ["Auth_API/Common/ClientAddressResolver.cs CoveredHeaderName"] = 2,
        ["Auth_API/Common/ClientAddressResolver.cs ForwardedForProof.HeaderName"] = 1,
        ["Auth_API/Common/ClientAddressResolver.cs X-Forwarded-For"] = 2,
        ["Auth_API/Common/ClientAddressResolver.cs X-Gateway-Forwarded-For-Proof"] = 1,
        // The proof's wire contract: the two header names, defined once for both hosts.
        ["Auth.Shared/Http/ForwardedForProof.cs X-Forwarded-For"] = 1,
        ["Auth.Shared/Http/ForwardedForProof.cs X-Gateway-Forwarded-For-Proof"] = 1,
        ["Auth.Shared/Http/ForwardedForProof.cs CoveredHeaderName"] = 1,
        // A refused request's diagnostic line, and the network its refusals are counted on.
        ["Auth_API/Common/Middleware/GatewayTokenValidationMiddleware.cs RemoteIpAddress"] = 1,
        // The API's one forwarded-headers middleware: the scheme alone.
        ["Auth_API/Program.cs UseForwardedHeaders"] = 1,
        ["Auth_API/Program.cs ForwardedHeadersOptions"] = 1,
    };

    [Fact]
    public void OnlyTheResolverAndTheRefusalLines_ReadTheClientAddress()
    {
        var root = ApiSourceScan.SolutionDirectory();
        var reads = new Dictionary<string, int>();
        var scanned = Projects.ToDictionary(project => project, _ => 0);

        foreach (var (file, source) in ApiSourceScan.ProductionSources())
        {
            var path = Path.GetRelativePath(root, file).Replace('\\', '/');
            var project = path.Split('/')[0];
            if (!scanned.ContainsKey(project))
            {
                continue;
            }

            scanned[project]++;
            var code = WithoutComments(source);
            foreach (var (name, pattern) in Reads)
            {
                var count = pattern.Matches(code).Count;
                if (count > 0)
                {
                    reads[$"{path} {name}"] = count;
                }
            }
        }

        scanned.Should().OnlyContain(pair => pair.Value > 0, "each project must really be read, or the guard proves nothing");
        reads.Should().BeEquivalentTo(AllowedReads,
            "a client address comes from IClientAddressResolver alone; a stored row has no provenance column (D-210-2)");
    }

    /// <summary>A parse of an address from text: an IPEndPoint too, which would read a port.</summary>
    private static readonly Regex AddressParse = new(@"\bIP(?:Address|EndPoint)\.(?:Try)?Parse\(");

    /// <summary>
    /// Every parse of an address from text in production code, by file. One reads the address a request or a
    /// socket states, with its port, brackets and zone; each other reads text that is no request's address.
    /// </summary>
    private static readonly Dictionary<string, int> AllowedAddressParses = new()
    {
        // The one reader of an address as a forwarded header or a socket states it: the resolver and every
        // limit read through it, RateLimitAddress.Parse included.
        ["Auth.Shared/Http/ClientAddressText.cs"] = 1,
        // An address this API stored itself: the sign-in risk comparison, its event handler, and the country lookup.
        ["Auth.Application/Features/Authentication/SignInRisk/ClientNetworkClassifier.cs"] = 1,
        ["Auth_API/Modules/Authentication/EventHandlers/SignInRiskEventHandler.cs"] = 1,
        ["Auth.Infrastructure/Services/GeoIpLookup.cs"] = 1,
        // An administrator's allowlist entries, in the domain and in the SDK.
        ["Auth.Domain/ValueObjects/IpAllowList.cs"] = 2,
        ["Auth.Sdk/Validation/AllowedIpMatcher.cs"] = 1,
        // An outbound host literal, and the ranges it is refused from.
        ["Auth.Infrastructure/Security/OutboundAddressGuard.cs"] = 2,
        // The documentation address the IP database is probed with.
        ["Auth.Infrastructure/IpIntelligence/IpDataLoader.cs"] = 1,
    };

    [Fact]
    public void TheAddressARequestStates_IsReadInOnePlace()
    {
        // Review of #232 (R2-14): the limits read an address through ClientAddressText, as the resolver does, so
        // the two never read one text two ways. A second reader, such as RateLimitAddress.Parse's former copy of
        // the rules, is a file this list does not name. Deliberate break: that copy back; red.
        var root = ApiSourceScan.SolutionDirectory();
        var parses = new Dictionary<string, int>();
        foreach (var (file, source) in ApiSourceScan.ProductionSources())
        {
            var count = AddressParse.Matches(WithoutComments(source)).Count;
            if (count > 0)
            {
                parses[Path.GetRelativePath(root, file).Replace('\\', '/')] = count;
            }
        }

        parses.Should().BeEquivalentTo(AllowedAddressParses, "an address a request states is read by ClientAddressText alone");
        WithoutComments(File.ReadAllText(Path.Combine(root, "Auth.Shared", "RateLimiting", "RateLimitSubject.cs")))
            .Should().MatchRegex(
                @"public static RateLimitAddress Parse\(string\? text\) =>\s*ClientAddressText\.TryParse\(text, out var parsed\) \? From\(parsed\) : Unknown;",
                "every limit reads an address as the resolver does");
    }

    /// <summary>
    /// What counts as reading a forwarding header in the API Gateway: its name, or an identifier that names one
    /// (OI-332 PR 2, T2-9). The gateway reads the connection's address by design; a header naming a client is
    /// read where EdgeTrust decides whether to believe it, and written or removed by the forwarding transforms.
    /// </summary>
    private static readonly (string Name, Regex Pattern)[] GatewayHeaderReads =
    [
        ("X-Forwarded-For", new Regex("X-Forwarded-For", RegexOptions.IgnoreCase)),
        ("X-Real-IP", new Regex("X-Real-IP", RegexOptions.IgnoreCase)),
        ("CF-Connecting-IP", new Regex("CF-Connecting-IP", RegexOptions.IgnoreCase)),
        ("True-Client-IP", new Regex("True-Client-IP", RegexOptions.IgnoreCase)),
        ("\"Forwarded\"", new Regex("\"Forwarded\"", RegexOptions.IgnoreCase)),
        ("X-Forwarded-Prefix", new Regex("X-Forwarded-Prefix", RegexOptions.IgnoreCase)),
        ("CF-Ray", new Regex("CF-Ray", RegexOptions.IgnoreCase)),
        ("\"Via\"", new Regex("\"Via\"", RegexOptions.IgnoreCase)),
        // The typed accessors of the same headers (review of #234).
        ("Headers.Via", new Regex(@"\b(?:Headers|HeaderNames)\.Via\b")),
        ("XForwardedFor", new Regex("XForwardedFor")),
        ("CoveredHeaderName", new Regex(@"\bCoveredHeaderName\b")),
        ("UseForwardedHeaders", new Regex(@"\bUseForwardedHeaders\b")),
        ("ForwardedHeadersOptions", new Regex(@"\bForwardedHeadersOptions\b")),
        // The one spelling of each in the gateway's files, ClientHeaderNames (review of #234).
        ("ClientHeaderNames.RealIp", new Regex(@"\bClientHeaderNames\.RealIp\b")),
        ("ClientHeaderNames.CfConnectingIp", new Regex(@"\bClientHeaderNames\.CfConnectingIp\b")),
        ("ClientHeaderNames.TrueClientIp", new Regex(@"\bClientHeaderNames\.TrueClientIp\b")),
        ("ClientHeaderNames.Forwarded", new Regex(@"\bClientHeaderNames\.Forwarded\b")),
        ("ClientHeaderNames.ForwardedPrefix", new Regex(@"\bClientHeaderNames\.ForwardedPrefix\b")),
        ("ClientHeaderNames.CfRay", new Regex(@"\bClientHeaderNames\.CfRay\b")),
        ("ClientHeaderNames.Via", new Regex(@"\bClientHeaderNames\.Via\b")),
        // The proxy's proof (R2-23), by its constant and by its name.
        ("EdgeProof.HeaderName", new Regex(@"\bEdgeProof\.HeaderName\b")),
        ("X-Edge-Proof", new Regex("X-Edge-Proof", RegexOptions.IgnoreCase)),
    ];

    private static readonly Dictionary<string, int> AllowedGatewayHeaderReads = new()
    {
        // EdgeTrust: the header a believed proxy names the client in, and the setting that chooses it.
        ["API_Gateway/Forwarding/EdgeTrustSettings.cs ClientHeaderNames.CfConnectingIp"] = 1,
        ["API_Gateway/Forwarding/EdgeTrustSettings.cs CoveredHeaderName"] = 1,
        ["API_Gateway/Forwarding/EdgeTrustSettings.cs XForwardedFor"] = 3,
        // The proxy's proof (R2-23): named in the refusal that asks for it and in the startup line, read where it is
        // checked, and removed from everything the gateway forwards.
        ["API_Gateway/Forwarding/EdgeTrustSettings.cs EdgeProof.HeaderName"] = 1,
        ["API_Gateway/Program.cs EdgeProof.HeaderName"] = 1,
        ["API_Gateway/Forwarding/EdgeClientResolver.cs EdgeProof.HeaderName"] = 1,
        ["API_Gateway/Forwarding/GatewayRequestTransforms.cs EdgeProof.HeaderName"] = 1,
        // The names the gateway's files write, one spelling each (review of #234).
        ["API_Gateway/Forwarding/ClientHeaderNames.cs X-Real-IP"] = 1,
        ["API_Gateway/Forwarding/ClientHeaderNames.cs CF-Connecting-IP"] = 1,
        ["API_Gateway/Forwarding/ClientHeaderNames.cs True-Client-IP"] = 1,
        ["API_Gateway/Forwarding/ClientHeaderNames.cs \"Forwarded\""] = 1,
        ["API_Gateway/Forwarding/ClientHeaderNames.cs X-Forwarded-Prefix"] = 1,
        ["API_Gateway/Forwarding/ClientHeaderNames.cs CF-Ray"] = 1,
        ["API_Gateway/Forwarding/ClientHeaderNames.cs \"Via\""] = 1,
        // E17: the seven headers a proxy adds, counted and never believed (rule 5, review of #234).
        ["API_Gateway/Forwarding/ForwardedHeadersSeen.cs CoveredHeaderName"] = 1,
        ["API_Gateway/Forwarding/ForwardedHeadersSeen.cs ClientHeaderNames.CfConnectingIp"] = 1,
        ["API_Gateway/Forwarding/ForwardedHeadersSeen.cs ClientHeaderNames.CfRay"] = 1,
        ["API_Gateway/Forwarding/ForwardedHeadersSeen.cs ClientHeaderNames.Via"] = 1,
        ["API_Gateway/Forwarding/ForwardedHeadersSeen.cs ClientHeaderNames.RealIp"] = 1,
        ["API_Gateway/Forwarding/ForwardedHeadersSeen.cs ClientHeaderNames.TrueClientIp"] = 1,
        ["API_Gateway/Forwarding/ForwardedHeadersSeen.cs ClientHeaderNames.Forwarded"] = 1,
        // The transforms: the forwarded-for header set to the client, and the five others removed.
        ["API_Gateway/Forwarding/GatewayRequestTransforms.cs XForwardedFor"] = 1,
        ["API_Gateway/Forwarding/GatewayRequestTransforms.cs ClientHeaderNames.RealIp"] = 1,
        ["API_Gateway/Forwarding/GatewayRequestTransforms.cs ClientHeaderNames.CfConnectingIp"] = 1,
        ["API_Gateway/Forwarding/GatewayRequestTransforms.cs ClientHeaderNames.TrueClientIp"] = 1,
        ["API_Gateway/Forwarding/GatewayRequestTransforms.cs ClientHeaderNames.Forwarded"] = 1,
        ["API_Gateway/Forwarding/GatewayRequestTransforms.cs ClientHeaderNames.ForwardedPrefix"] = 1,
        // The proof's stamp, over the one value the transforms set.
        ["API_Gateway/Forwarding/ForwardedForProofStamp.cs CoveredHeaderName"] = 1,
    };

    [Fact]
    public void TheGateway_ReadsAForwardingHeader_OnlyInEdgeTrustAndItsTransforms()
    {
        // Deliberate break: Program.cs reads CF-Connecting-IP for its request log; red.
        var root = ApiSourceScan.SolutionDirectory();
        var reads = new Dictionary<string, int>();
        var scanned = 0;
        foreach (var (file, source) in ApiSourceScan.ProductionSources())
        {
            var path = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (!path.StartsWith("API_Gateway/", StringComparison.Ordinal))
            {
                continue;
            }

            scanned++;
            var code = WithoutComments(source);
            foreach (var (name, pattern) in GatewayHeaderReads)
            {
                var count = pattern.Matches(code).Count;
                if (count > 0)
                {
                    reads[$"{path} {name}"] = count;
                }
            }
        }

        scanned.Should().BeGreaterThan(10, "the gateway's files must really be read");
        reads.Should().BeEquivalentTo(AllowedGatewayHeaderReads,
            "only EdgeTrust believes a header that names a client, and only from a known proxy");
    }

    [Fact]
    public void TheScan_LeavesOutTestProjects_ByTheirDirectory_NotByAWordInAPath()
    {
        // The source guards read what ApiSourceScan yields: a production file skipped there is skipped by all.
        var testProjects = ApiSourceScan.TestProjectDirectories();

        testProjects.Should().Equal("Auth_API.Tests");
        ApiSourceScan.IsProductionPath("Auth_API/Common/Tests/AnotherReader.cs", testProjects).Should().BeTrue();
        ApiSourceScan.IsProductionPath("Auth.Shared/Http/ForwardedForTests.cs", testProjects).Should().BeTrue();
        ApiSourceScan.IsProductionPath("Auth_API.Tests/Common/ClientAddressResolverTests.cs", testProjects).Should().BeFalse();
        ApiSourceScan.IsProductionPath("Auth_API/obj/Release/net10.0/Generated.cs", testProjects).Should().BeFalse();
        ApiSourceScan.IsProductionPath("Auth_API/bin/Release/net10.0/Copied.cs", testProjects).Should().BeFalse();
    }

    [Fact]
    public void TheOldResolver_IsGone()
    {
        foreach (var (file, source) in ApiSourceScan.ProductionSources())
        {
            Path.GetFileName(file).Should().NotBe("ClientIpResolver.cs");
            WithoutComments(source).Should().NotContain("ClientIpResolver", $"{file} must read the one resolver");
        }
    }

    [Fact]
    public void WithoutComments_KeepsCode_AndStrings()
    {
        // The guard's own tool: a comment is never counted, a string always is.
        var code = WithoutComments(
            "var a = x.RemoteIpAddress; // y.RemoteIpAddress\n/* z.RemoteIpAddress */\nvar b = \"https://h/x\"; var c = \"X-Real-IP\";");

        Reads[0].Pattern.Matches(code).Count.Should().Be(1);
        code.Should().Contain("\"https://h/x\"").And.Contain("X-Real-IP");
    }

    [Fact]
    public void TheReads_CatchANameWrittenAsAnIdentifierOrAPattern()
    {
        // The forms a literal-only guard let through (review of #232).
        static int Count(string name, string code) => Reads.Single(read => read.Name == name).Pattern.Matches(code).Count;

        Count("RemoteIpAddress", "if (context.Connection is { RemoteIpAddress: var address }) { }").Should().Be(1);
        Count("XForwardedFor", "var name = ForwardedHeadersDefaults.XForwardedForHeaderName;").Should().Be(1);
        Count("REMOTE_ADDR", "var address = context.GetServerVariable(\"REMOTE_ADDR\");").Should().Be(1);
        Count("CoveredHeaderName", "var value = Request.Headers[ForwardedForProof.CoveredHeaderName];").Should().Be(1);
        Count("UseForwardedHeaders", "app.UseForwardedHeaders();").Should().Be(1);
    }

    /// <summary>The source without its comments; string literals, raw ones included, are kept whole.</summary>
    private static string WithoutComments(string source) =>
        Regex.Replace(
            source,
            @"(?<string>""""""[\s\S]*?""""""|@""(?:""""|[^""])*""|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])')|//[^\n]*|/\*[\s\S]*?\*/",
            match => match.Groups["string"].Success ? match.Value : string.Empty);
}
