using System.Text.RegularExpressions;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.Authentication.SignInRisk;

/// <summary>
/// S25 (AD2, D-210-2): a stored sign-in row records no provenance, so every row enters later
/// baselines as if the gateway had stated its address. That holds only while no sign-in exit
/// passes any other address: today every exit passes the resolver's
/// (<c>ApiController.GetClientIpAddress</c>), and the resolver is the one place that falls back to
/// the socket's peer. This pins that premise where it can break: a new read of the socket
/// address in the API host.
/// </summary>
/// <remarks>
/// The two reads in <c>GatewayTokenValidationMiddleware</c> only log a refused request; they never
/// reach a sign-in. Comment lines are not reads. Deliberate break: read
/// <c>HttpContext.Connection.RemoteIpAddress</c> in any controller → red.
/// </remarks>
public class SocketAddressReadGuardTests
{
    private static readonly Dictionary<string, int> AllowedReads = new()
    {
        // The resolver's fallback when no gateway stated an address (provenance Socket).
        ["ClientIpResolver.cs"] = 1,
        // A refused request's diagnostic lines.
        ["GatewayTokenValidationMiddleware.cs"] = 2,
    };

    [Fact]
    public void OnlyTheResolverAndTheRefusalLines_ReadTheSocketAddress_InTheApiHost()
    {
        var api = $"{Path.DirectorySeparatorChar}Auth_API{Path.DirectorySeparatorChar}";
        var reads = new Dictionary<string, int>();
        foreach (var (file, source) in ApiSourceScan.ProductionSources())
        {
            if (!file.Contains(api, StringComparison.Ordinal))
            {
                continue;
            }

            var count = source.Split('\n')
                .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                .Sum(line => Regex.Matches(line, @"\.RemoteIpAddress\b").Count);
            if (count > 0)
            {
                reads[Path.GetFileName(file)] = count;
            }
        }

        reads.Should().BeEquivalentTo(AllowedReads,
            "a sign-in's address comes from the resolver alone; a stored row has no provenance column (D-210-2)");
    }
}
