using System.Net;
using System.Text.RegularExpressions;
using Auth.Application.Configuration;
using Auth.Application.Security;
using Auth.Domain.Enums;
using Auth.Infrastructure.Security;
using Auth.Shared.Http;
using Auth_API.Common;
using Auth_API.Tests.BotDefense;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Security;

/// <summary>
/// T2-6 of OI-332 PR 2 (IP8): the posture of where this API's client addresses come from. Four lines, each at its
/// level: the gateway check off (Critical outside Development), an exempt path under /api/ (Critical), Legacy trust
/// (Warning), and more than a fifth of the limits' addresses from the connection in ten minutes (Warning, at 21% and
/// not at 20%). The share is fed where a policy reads the address it counts on, never in the resolver, so the API
/// Gateway's settings poll is not counted. Deliberate break: the counter fed in the resolver; red.
/// </summary>
public sealed class ClientIpPostureTests
{
    private readonly AdjustableTimeProvider _clock = new();
    private readonly ClientAddressProvenanceCounter _counter;

    public ClientIpPostureTests() => _counter = new ClientAddressProvenanceCounter(_clock);

    private ClientIpPostureContributor Contributor(
        Action<GatewaySettings>? configure = null,
        bool development = false,
        ForwardedForTrust inForce = ForwardedForTrust.GatewayProof)
    {
        var services = new ServiceCollection();
        services.Configure<GatewaySettings>(settings =>
        {
            settings.ExemptPaths = [.. GatewaySettings.DefaultExemptPaths];
            configure?.Invoke(settings);
        });
        return new ClientIpPostureContributor(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new FakeEnvironment(production: !development, development: development),
            _counter,
            new ForwardedForTrustInForce(inForce));
    }

    private static SecurityPostureLine? Line(SecurityPosture posture, string identifier) =>
        posture.Lines.SingleOrDefault(line => line.MessageTemplate.Contains(identifier + ":", StringComparison.Ordinal));

    private void Count(int socket, int gateway)
    {
        for (var i = 0; i < socket; i++)
        {
            _counter.Count(ClientAddressProvenance.Socket);
        }

        for (var i = 0; i < gateway; i++)
        {
            _counter.Count(ClientAddressProvenance.Gateway);
        }
    }

    [Fact]
    public async Task AsShipped_ItWritesOneInformationLine()
    {
        var posture = await Contributor().EvaluateAsync(CancellationToken.None);

        posture.Level.Should().Be(SecurityPostureLevel.Ok);
        posture.Reasons.Should().BeEmpty();
        posture.Lines.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Information);
        posture.State.Should().Be("ok");
    }

    [Fact]
    public async Task TheGatewayCheckOff_IsCritical_OutsideDevelopment_AndNamesTheLayoutWithoutAGateway()
    {
        var production = await Contributor(settings => settings.ValidationEnabled = false).EvaluateAsync(CancellationToken.None);
        var development = await Contributor(settings => settings.ValidationEnabled = false, development: true)
            .EvaluateAsync(CancellationToken.None);

        var line = Line(production, "clientip.gateway-validation-off");
        line.Should().NotBeNull();
        line!.Level.Should().Be(LogLevel.Critical);
        line.MessageTemplate.Should().Contain("Layout A").And.Contain("on purpose").And.Contain("Layout B");
        production.Reasons.Should().Equal("clientip.gateway-validation-off");
        Line(development, "clientip.gateway-validation-off").Should().BeNull("Development turns the check off on purpose");
    }

    [Theory]
    [InlineData("/api/")]
    [InlineData("/api")]
    [InlineData("/API/v1")]
    public async Task AnExemptPathUnderApi_IsCritical_InTheEffectiveList(string entry)
    {
        var posture = await Contributor(settings => settings.ExemptPaths = [.. GatewaySettings.DefaultExemptPaths, entry])
            .EvaluateAsync(CancellationToken.None);

        var line = Line(posture, "clientip.exempt-path-overlap");
        line.Should().NotBeNull();
        line!.Level.Should().Be(LogLevel.Critical);
        line.Arguments.Should().Equal(entry);
        posture.State.Should().Contain(entry);
    }

    /// <summary>
    /// The trust this process runs with, read at its start as the resolver reads it, not the file's value after a
    /// reload (review of #234). Deliberate break: the line read from the options again; red.
    /// </summary>
    [Fact]
    public async Task LegacyTrust_IsAWarning_AsTheProcessRunsWithIt_WhateverTheFileSaysSince()
    {
        var editedBack = await Contributor(
                settings => settings.ForwardedForTrust = ForwardedForTrust.GatewayProof, inForce: ForwardedForTrust.Legacy)
            .EvaluateAsync(CancellationToken.None);
        var editedTo = await Contributor(
                settings => settings.ForwardedForTrust = ForwardedForTrust.Legacy, inForce: ForwardedForTrust.GatewayProof)
            .EvaluateAsync(CancellationToken.None);

        Line(editedBack, "clientip.legacy-trust")!.Level.Should().Be(LogLevel.Warning, "the process still believes what Legacy believes");
        Line(editedTo, "clientip.legacy-trust").Should().BeNull("the process does not run with Legacy until it restarts");
    }

    [Theory]
    [InlineData(21, 79, true)]
    [InlineData(20, 80, false)]
    [InlineData(19, 0, false)]
    public async Task TheShareFromTheConnection_IsAWarningAboveAFifth(int socket, int gateway, bool warned)
    {
        Count(socket, gateway);

        var posture = await Contributor().EvaluateAsync(CancellationToken.None);

        var line = Line(posture, "clientip.socket-share");
        if (warned)
        {
            line!.Level.Should().Be(LogLevel.Warning);
            line.Arguments.Should().Equal(socket, socket + gateway);
        }
        else
        {
            line.Should().BeNull(socket + gateway < ClientAddressProvenanceCounter.MinimumCounted
                ? "fewer than twenty addresses say nothing"
                : "a fifth is not more than a fifth");
        }
    }

    [Fact]
    public async Task TheShare_IsTheLastTenMinutes()
    {
        Count(socket: 30, gateway: 0);
        _clock.Advance(ClientAddressProvenanceCounter.Window);

        _counter.LastTenMinutes().Should().Be((0, 0));
        Line(await Contributor().EvaluateAsync(CancellationToken.None), "clientip.socket-share").Should().BeNull();
    }

    [Fact]
    public void TheResolverCountsNothing_TheLimitsCountTheAddressTheyRead()
    {
        // The API Gateway's settings poll: no proof, and no limit reads its address.
        var services = new ServiceCollection().AddTestClientAddressResolver().BuildServiceProvider();
        var poll = new DefaultHttpContext { RequestServices = services };
        poll.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.20");
        var counter = services.GetRequiredService<ClientAddressProvenanceCounter>();

        poll.ResolveClientAddress().Provenance.Should().Be(ClientAddressProvenance.Socket);
        counter.LastTenMinutes().Should().Be((0, 0), "the resolver answers every reader, and counts for none");

        var limited = new DefaultHttpContext { RequestServices = services };
        limited.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.20");
        limited.ResolveCountedClientAddress();
        counter.LastTenMinutes().Should().Be((1, 1));

        // A request is counted once, however many of its limits read the address (review of #234).
        limited.ResolveCountedClientAddress();
        counter.LastTenMinutes().Should().Be((1, 1));
    }

    [Fact]
    public void ThePoliciesThatCountOnTheAddress_FeedTheShare_AndNothingElseDoes()
    {
        var feeds = ApiSourceScan.ProductionSources()
            .SelectMany(source => Regex.Matches(source.Source, @"\.ResolveCountedClientAddress\(\)")
                .Select(_ => Path.GetRelativePath(ApiSourceScan.SolutionDirectory(), source.File).Replace('\\', '/')))
            .GroupBy(path => path)
            .ToDictionary(group => group.Key, group => group.Count());

        feeds.Should().BeEquivalentTo(new Dictionary<string, int>
        {
            // The shared Caller(...) of the address-or-person policies, and the token policy.
            ["Auth_API/Program.cs"] = 2,
            // R1, the authorization requests' ceiling (OI-326 PR E).
            ["Auth_API/Common/RateLimiting/AuthorizationRequestLimits.cs"] = 1,
            // The anonymous sign-in allowance and the passkey lookup's, the app-read and apikey-validate
            // partitions, and the token endpoint's failure allowance (review of #234).
            ["Auth_API/Common/Middleware/SignInAllowanceMiddleware.cs"] = 1,
            ["Auth_API/Common/Middleware/PasskeyLookupAllowanceMiddleware.cs"] = 1,
            ["Auth_API/Common/Middleware/ApplicationReadClassificationMiddleware.cs"] = 1,
            ["Auth_API/Common/Middleware/TokenClientClassificationMiddleware.cs"] = 1,
        });
    }

    [Fact]
    public void TheContributorAndItsCounter_AreRegistered()
    {
        var program = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "Program.cs"));

        program.Should().MatchRegex(
            @"builder\.Services\.AddSingleton<ClientAddressProvenanceCounter>\(\);\s*" +
            @"builder\.Services\.AddSingleton<ISecurityPostureContributor, ClientIpPostureContributor>\(\);\s*" +
            @"builder\.Services\.AddHostedService<SecurityPostureCheck>\(\);",
            "one counter for the process, read by the posture that the posture check runs");
        program.Should().MatchRegex(
            @"builder\.Services\.AddSingleton\(new ForwardedForTrustInForce\(forwardedForTrust\)\);",
            "the posture reports the trust the resolver was built with");
    }
}
