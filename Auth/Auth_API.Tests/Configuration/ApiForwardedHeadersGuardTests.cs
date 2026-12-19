using System.Text.RegularExpressions;
using Auth.Shared.Configuration;
using Auth_API.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// T4 of OI-332 PR 1: the API's own forwarded headers. <c>UseForwardedHeaders</c> takes the scheme alone, so
/// the connection's address stays the socket's peer, and the framework's switch that would take any caller's
/// forwarded address refuses the start. Deliberate break: put <c>XForwardedFor</c> back into
/// <c>UseForwardedHeaders</c>; red. T2-2 of PR 2: the same check, moved to Auth.Shared, refuses the API
/// Gateway's start too, and names where the switch was set. Deliberate break: the gateway does not check; red.
/// </summary>
public sealed class ApiForwardedHeadersGuardTests
{
    private static string ApiProgram() =>
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "Program.cs"));

    private static IConfiguration Configuration(string? value) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [ForwardedHeadersGuard.FrameworkSwitch] = value })
            .Build();

    [Theory]
    [InlineData("true")]
    [InlineData("True")]
    [InlineData("TRUE")]
    public void TheFrameworkSwitch_On_RefusesTheStart(string value)
    {
        var start = () => ForwardedHeadersGuard.EnsureFrameworkForwardingIsOff(Configuration(value));

        start.Should().Throw<InvalidOperationException>()
            .WithMessage("Refusing to start: ForwardedHeaders_Enabled is true*ASPNETCORE_FORWARDEDHEADERS_ENABLED*");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("")]
    [InlineData(" true")]
    public void TheFrameworkSwitch_AsTheFrameworkReadsIt_Off_Starts(string? value)
    {
        var start = () => ForwardedHeadersGuard.EnsureFrameworkForwardingIsOff(Configuration(value));

        start.Should().NotThrow("the framework turns its middleware on only for \"true\", ignoring case");
    }

    [Fact]
    public void TheEnvironmentVariable_ReachesTheSameKey()
    {
        // ASPNETCORE_FORWARDEDHEADERS_ENABLED arrives without its prefix; configuration keys ignore case.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FORWARDEDHEADERS_ENABLED"] = "true" })
            .Build();

        var start = () => ForwardedHeadersGuard.EnsureFrameworkForwardingIsOff(configuration);

        start.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void TheRefusal_NamesTheSourceThatSetTheSwitch_InWordsForEitherHost()
    {
        var start = () => ForwardedHeadersGuard.EnsureFrameworkForwardingIsOff(Configuration("true"));

        var refusal = start.Should().Throw<InvalidOperationException>().Which.Message;
        refusal.Should().Contain("set by MemoryConfigurationProvider", "the source an operator removes it from");
        refusal.Should().NotContain("this API").And.NotContain("this process", "one text serves both hosts");
    }

    [Fact]
    public void AnEnvironmentVariable_IsNamedAsTheSource()
    {
        // As the hosts read it: a prefixed environment variable, prefix removed, key matched ignoring case.
        const string prefix = "OI332_PR2_GUARD_TEST_";
        Environment.SetEnvironmentVariable(prefix + "FORWARDEDHEADERS_ENABLED", "TRUE");
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [ForwardedHeadersGuard.FrameworkSwitch] = "false" })
                .AddEnvironmentVariables(prefix)
                .Build();

            var start = () => ForwardedHeadersGuard.EnsureFrameworkForwardingIsOff(configuration);

            start.Should().Throw<InvalidOperationException>()
                .WithMessage($"*set by EnvironmentVariablesConfigurationProvider Prefix: '{prefix}'*",
                    "the last source that holds the key is the one the framework reads");
        }
        finally
        {
            Environment.SetEnvironmentVariable(prefix + "FORWARDEDHEADERS_ENABLED", null);
        }
    }

    [Fact]
    public void TheGateway_RunsTheSameCheck_AsAStartupStep_BeforeItsHostIsBuilt()
    {
        var program = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "API_Gateway", "Program.cs"));

        var check = Regex.Match(program,
            @"StartupStep\.Run\(\s*""forwarded-headers switch check"",\s*\(\) => ForwardedHeadersGuard\.EnsureFrameworkForwardingIsOff\(builder\.Configuration\)\);");
        check.Success.Should().BeTrue("the gateway counts, forwards and proves the connection's address");
        check.Index.Should().BeLessThan(program.IndexOf("var app = builder.Build();", StringComparison.Ordinal),
            "the framework's middleware is inserted when the host is built");
    }

    [Fact]
    public void UseForwardedHeaders_TakesTheSchemeAlone()
    {
        var program = ApiProgram();

        var calls = Regex.Matches(program, @"app\.UseForwardedHeaders\((?<options>[^;]*)\);");
        calls.Should().ContainSingle("the API forwards headers in one place");
        Regex.Replace(calls[0].Groups["options"].Value, @"\s+", " ")
            .Should().Be("new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedProto }",
                "with XForwardedFor the framework would rewrite the connection's address from a header (OI-332)");
    }

    [Fact]
    public void TheSwitchCheck_RunsAsAStartupStep_BeforeTheHostIsBuilt()
    {
        var program = ApiProgram();

        var check = Regex.Match(program,
            @"StartupStep\.Run\(\s*""forwarded-headers switch check"",\s*\(\) => ForwardedHeadersGuard\.EnsureFrameworkForwardingIsOff\(builder\.Configuration\)\);");
        check.Success.Should().BeTrue("a refusal is one Fatal line and a stopped process");
        var build = program.IndexOf("var app = builder.Build();", StringComparison.Ordinal);
        build.Should().BePositive();
        check.Index.Should().BeLessThan(build, "the framework's middleware is inserted when the host is built");
    }
}
