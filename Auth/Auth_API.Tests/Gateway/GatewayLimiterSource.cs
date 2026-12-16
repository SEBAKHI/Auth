using System.Text.RegularExpressions;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// The gateway's bucket builders as source text (<c>API_Gateway/RateLimiting/GatewayPartitions.cs</c>), for the guards
/// that pin the shape of its buckets. Since the review of #231 (R2-7) the global bucket and the auth, token, api and
/// admin policies are built there, and the tests run those builders as they are; Program.cs only calls them.
/// </summary>
internal static class GatewayLimiterSource
{
    /// <summary>The builders' file, comment lines dropped and line ends normalized.</summary>
    public static string Partitions => CodeOnly(Read("API_Gateway", "RateLimiting", "GatewayPartitions.cs"));

    /// <summary>The prefix every builder's bucket counts under: the settings version, then the barrier's partition.</summary>
    public const string PrefixHelper =
        "private static string Prefix(int settingsVersion, HttpContext context) =>\n        BrowserRequestBarrier.PartitionPrefix($\"v{settingsVersion}:\", context);";

    /// <summary>The body of the builder <paramref name="name"/>: from its signature to the next member.</summary>
    public static string Builder(string name)
    {
        var code = Partitions;
        var start = code.IndexOf($"public static RateLimitPartition<string> {name}(", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the gateway builds its {0} bucket in GatewayPartitions", name);
        var next = new[]
        {
            code.IndexOf("public static RateLimitPartition<string> ", start + 1, StringComparison.Ordinal),
            code.IndexOf("private static string Prefix(", start + 1, StringComparison.Ordinal),
        }.Where(index => index > 0).Min();
        return code[start..next];
    }

    /// <summary>
    /// Program.cs building with the builder <paramref name="name"/> right after <paramref name="opening"/>: from the
    /// request's own limits, settings version and network, and the host's /48 layer.
    /// </summary>
    public static Regex Wiring(string opening, string name) =>
        new(Regex.Escape(opening) + @"\s*"
            + Regex.Escape($"GatewayPartitions.{name}(context, Limits(context), SettingsVersion(context), ClientId(context), wide));"));

    private static string Read(params string[] relativeParts) =>
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), Path.Combine(relativeParts))).Replace("\r\n", "\n");

    private static string CodeOnly(string source) =>
        string.Join('\n', source.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
}
