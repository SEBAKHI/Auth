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
/// removed. Allowed: the resolver (one socket read, the header it names), and the two lines of
/// <c>GatewayTokenValidationMiddleware</c> that log a refused request, which never reach a sign-in. The API's
/// <c>UseForwardedHeaders</c> takes <c>XForwardedProto</c> alone and names no header here.
/// </para>
/// <para>
/// Deliberate break: read <c>HttpContext.Connection.RemoteIpAddress</c> in <c>AuthController</c> → red.
/// </para>
/// </remarks>
public class SocketAddressReadGuardTests
{
    private static readonly string[] Projects = ["Auth_API", "Auth.Application", "Auth.Infrastructure", "Auth.Shared"];

    /// <summary>What counts as reading a client address, case-insensitive for the header names.</summary>
    private static readonly (string Name, Regex Pattern)[] Reads =
    [
        ("RemoteIpAddress", new Regex(@"\.RemoteIpAddress\b")),
        ("X-Forwarded-For", new Regex("X-Forwarded-For", RegexOptions.IgnoreCase)),
        ("X-Real-IP", new Regex("X-Real-IP", RegexOptions.IgnoreCase)),
        ("CF-Connecting-IP", new Regex("CF-Connecting-IP", RegexOptions.IgnoreCase)),
        ("True-Client-IP", new Regex("True-Client-IP", RegexOptions.IgnoreCase)),
        ("\"Forwarded\"", new Regex("\"Forwarded\"", RegexOptions.IgnoreCase)),
    ];

    private static readonly Dictionary<string, int> AllowedReads = new()
    {
        // The resolver: its socket fallback, and the header it alone reads (its name, and one warning that names it).
        ["ClientAddressResolver.cs RemoteIpAddress"] = 1,
        ["ClientAddressResolver.cs X-Forwarded-For"] = 2,
        // A refused request's diagnostic lines.
        ["GatewayTokenValidationMiddleware.cs RemoteIpAddress"] = 2,
    };

    [Fact]
    public void OnlyTheResolverAndTheRefusalLines_ReadTheClientAddress()
    {
        var reads = new Dictionary<string, int>();
        var scanned = Projects.ToDictionary(project => project, _ => 0);

        foreach (var (file, source) in ApiSourceScan.ProductionSources())
        {
            var project = Projects.SingleOrDefault(name =>
                file.Contains($"{Path.DirectorySeparatorChar}{name}{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
            if (project is null)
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
                    reads[$"{Path.GetFileName(file)} {name}"] = count;
                }
            }
        }

        scanned.Should().OnlyContain(pair => pair.Value > 0, "each project must really be read, or the guard proves nothing");
        reads.Should().BeEquivalentTo(AllowedReads,
            "a client address comes from IClientAddressResolver alone; a stored row has no provenance column (D-210-2)");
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

    /// <summary>The source without its comments; string literals, raw ones included, are kept whole.</summary>
    private static string WithoutComments(string source) =>
        Regex.Replace(
            source,
            @"(?<string>""""""[\s\S]*?""""""|@""(?:""""|[^""])*""|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])')|//[^\n]*|/\*[\s\S]*?\*/",
            match => match.Groups["string"].Success ? match.Value : string.Empty);
}
