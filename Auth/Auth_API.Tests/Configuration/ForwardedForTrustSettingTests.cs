using Auth.Application.Configuration;
using Auth_API.Common;
using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// Rule 7 of OI-332 PR 1, and the review of #232 (R2-9): <c>Gateway:ForwardedForTrust</c>, read once at startup
/// inside the "forwarded-for trust" step (<c>StartupStepCoverageTests</c> holds the step). Unset is GatewayProof;
/// a value that is not one of its names refuses the start, naming the key; every start under Legacy writes a
/// Warning that says the address is forgeable. Deliberate break (MP7): the Warning lowered to Debug; red.
/// </summary>
public sealed class ForwardedForTrustSettingTests
{
    private sealed class Collect : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private static (ForwardedForTrust Trust, List<LogEvent> Events) Read(string? value)
    {
        var sink = new Collect();
        using var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [ForwardedForTrustSetting.ConfigurationKey] = value })
            .Build();

        return (ForwardedForTrustSetting.Read(configuration, logger), sink.Events);
    }

    [Fact]
    public void TheKey_IsTheGatewaySettingsMember()
    {
        ForwardedForTrustSetting.ConfigurationKey.Should().Be("Gateway:ForwardedForTrust");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("GatewayProof")]
    [InlineData("gatewayproof")]
    public void GatewayProof_IsTheDefault_AndWritesNothing(string? value)
    {
        var (trust, events) = Read(value);

        trust.Should().Be(ForwardedForTrust.GatewayProof);
        events.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Legacy")]
    [InlineData(" legacy ")]
    public void Legacy_WarnsAtEveryStart_ThatTheAddressCanBeForged(string value)
    {
        var (trust, events) = Read(value);

        trust.Should().Be(ForwardedForTrust.Legacy);
        events.Should().ContainSingle();
        events[0].Level.Should().Be(LogEventLevel.Warning, "a production log level of Warning keeps it");
        events[0].RenderMessage().Should().Be(
            "Gateway:ForwardedForTrust is Legacy: a request without a valid API Gateway proof is counted and recorded " +
            "on the first address its forwarded-for header states, which any caller can forge. Set it back to " +
            "GatewayProof; SUNSET(S15) removes Legacy.");
    }

    [Theory]
    [InlineData("Legacyy")]
    [InlineData("Off")]
    [InlineData("1")]
    [InlineData("GatewayProof,Legacy")]
    public void AValueThatIsNotOneOfTheNames_RefusesTheStart_NamingTheKey(string value)
    {
        var read = () => Read(value);

        read.Should().Throw<InvalidOperationException>()
            .WithMessage("Refusing to start: Gateway:ForwardedForTrust must be GatewayProof*or Legacy*");
    }
}
