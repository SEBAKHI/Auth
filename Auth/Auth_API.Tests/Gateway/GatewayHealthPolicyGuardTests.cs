using Auth_API.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Yarp.ReverseProxy.Health;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// S14: the gateway keeps sending to a cluster none of whose destinations is healthy. With one API
/// behind it, a failing health check would otherwise stop every request there is. The gateway's own
/// settings say so, where a new version of YARP cannot decide it differently.
/// </summary>
public sealed class GatewayHealthPolicyGuardTests
{
    [Fact]
    public void EveryCluster_KeepsSending_WhenNoDestinationIsHealthy()
    {
        var clusters = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(ApiSourceScan.SolutionDirectory(), "API_Gateway", "appsettings.json"))
            .Build()
            .GetSection("ReverseProxy:Clusters")
            .GetChildren()
            .ToList();

        clusters.Should().NotBeEmpty("the scan must reach the gateway's clusters");
        clusters.Should().OnlyContain(cluster =>
            cluster["HealthCheck:AvailableDestinationsPolicy"] == HealthCheckConstants.AvailableDestinations.HealthyOrPanic);
    }
}
