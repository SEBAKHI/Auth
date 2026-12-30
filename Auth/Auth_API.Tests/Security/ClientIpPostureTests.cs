using System.Net;
using System.Text.RegularExpressions;
using Auth.Application.Configuration;
using Auth.Application.Security;
using Auth.Domain.Enums;
using Auth.Infrastructure.Security;
using Auth.Shared.Http;
using Auth_API.Common;
using Auth_API.Common.Middleware;
using Auth_API.Tests.BotDefense;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Security;

/// <summary>
/// T2-6 of OI-332 PR 2 (IP8): the posture of where this API's client addresses come from. Four lines, each at its
/// level: the gateway check off (Critical outside Development), an exempt path under /api/ (Critical), Legacy trust
/// (Warning), and, of at least twenty requests that carried a gateway proof in ten minutes, more than a fifth whose
/// proof does not verify (Warning, at 21% and not at 20%). The resolver counts each request that carries a proof,
/// once, and no other (decided 2026-12-19, R2-18). Deliberate break: a request without a proof counted; red. Review
/// of #234:
/// the re-check cadence within the counter's window (R2-3), the entry "/" (R2-4), the floor of twenty itself
/// (R2-12), and the exempt list bound as the API binds it (R2-14). Deliberate breaks: no re-check cadence; the
/// floor read as more than twenty; red.
/// </summary>
public sealed class ClientIpPostureTests
{
    private readonly AdjustableTimeProvider _clock = new();
    private readonly GatewayProofCounter _counter;

    public ClientIpPostureTests() => _counter = new GatewayProofCounter(_clock);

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

    // As Auth_API/Program.cs binds the section: the configuration's layers, then the normaliser after every bind.
    private ClientIpPostureContributor Contributor(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.Configure<GatewaySettings>(configuration.GetSection(GatewaySettings.SectionName));
        services.PostConfigure<GatewaySettings>(SettingsArrayNormalizer.Apply);
        return new ClientIpPostureContributor(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new FakeEnvironment(production: true, development: false),
            _counter,
            new ForwardedForTrustInForce(ForwardedForTrust.GatewayProof));
    }

    private static SecurityPostureLine? Line(SecurityPosture posture, string identifier) =>
        posture.Lines.SingleOrDefault(line => line.MessageTemplate.Contains(identifier + ":", StringComparison.Ordinal));

    private void CountProofs(int failed, int verified)
    {
        for (var i = 0; i < failed; i++)
        {
            _counter.CountProof(verified: false);
        }

        for (var i = 0; i < verified; i++)
        {
            _counter.CountProof(verified: true);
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

    /// <summary>
    /// The list in force, bound as the API binds it (review of #234, R2-14): the settings file's six below, a higher
    /// layer above that adds an entry at the next index, as the database settings layer does, and the normaliser
    /// after the bind. The entry arrives after a first evaluation and padded, so a contributor that read the list
    /// once, or read the section without the normaliser, would name nothing or the padded text; red.
    /// </summary>
    [Theory]
    [InlineData("/api/")]
    [InlineData("/api")]
    [InlineData("/API/v1")]
    [InlineData("/")]
    public async Task AnExemptPathUnderApi_IsCritical_InTheEffectiveList(string entry)
    {
        string[] file = ["/.well-known/", "/health", "/ready", "/swagger", "/openapi", "/uploads/"];
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(file.Select((path, index) =>
                new KeyValuePair<string, string?>($"Gateway:ExemptPaths:{index}", path)))
            .AddInMemoryCollection()
            .Build();
        var contributor = Contributor(configuration);
        Line(await contributor.EvaluateAsync(CancellationToken.None), "clientip.exempt-path-overlap")
            .Should().BeNull("the settings file's list exempts nothing under /api/");

        configuration.Providers.OfType<MemoryConfigurationProvider>().Last()
            .Set($"Gateway:ExemptPaths:{file.Length}", $" {entry} ");
        var posture = await contributor.EvaluateAsync(CancellationToken.None);

        var line = Line(posture, "clientip.exempt-path-overlap");
        line.Should().NotBeNull("each evaluation reads the list in force");
        line!.Level.Should().Be(LogLevel.Critical);
        line.Arguments.Should().Equal([entry], "the line names the entry as the list in force holds it");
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
    [InlineData(5, 15, true)]
    [InlineData(19, 0, false)]
    public async Task TheShareOfProofsThatDoNotVerify_IsAWarningAboveAFifth(int failed, int verified, bool warned)
    {
        CountProofs(failed, verified);

        var posture = await Contributor().EvaluateAsync(CancellationToken.None);

        var line = Line(posture, "clientip.socket-share");
        if (warned)
        {
            line!.Level.Should().Be(LogLevel.Warning);
            line.Arguments.Should().Equal(failed, failed + verified);
        }
        else
        {
            line.Should().BeNull(failed + verified < GatewayProofCounter.MinimumCounted
                ? "fewer than twenty proofs say nothing"
                : "a fifth is not more than a fifth");
        }
    }

    /// <summary>
    /// The share changes with traffic, so the posture check evaluates it again, and at least once in every window
    /// the counter sums: a finding can then never age out of the window between two checks (review of #234, R2-3).
    /// </summary>
    [Fact]
    public void ThePosture_IsEvaluatedAgain_WithinTheCountersWindow()
    {
        var every = Contributor().ReevaluateEvery;

        every.Should().NotBeNull("a share read once at start-up says nothing about the traffic since");
        every!.Value.Should().BePositive()
            .And.BeLessThanOrEqualTo(GatewayProofCounter.Window);
    }

    /// <summary>
    /// Where the gateway check is off (Layout A) no gateway sends proofs, so a proof there is a caller's: the share is
    /// not read, and a caller cannot raise the line by sending proofs that do not verify. Deliberate break: the share
    /// read with the check off; red.
    /// </summary>
    [Fact]
    public async Task WhereTheGatewayCheckIsOff_TheShareIsNotRead()
    {
        CountProofs(failed: 30, verified: 0);

        var posture = await Contributor(settings => settings.ValidationEnabled = false).EvaluateAsync(CancellationToken.None);

        Line(posture, "clientip.socket-share").Should().BeNull();
        Line(posture, "clientip.gateway-validation-off").Should().NotBeNull("the check off is its own line");
    }

    [Fact]
    public async Task TheShare_IsTheLastTenMinutes()
    {
        CountProofs(failed: 30, verified: 0);
        _clock.Advance(GatewayProofCounter.Window);

        _counter.LastTenMinutes().Should().Be((0, 0));
        Line(await Contributor().EvaluateAsync(CancellationToken.None), "clientip.socket-share").Should().BeNull();
    }

    /// <summary>
    /// R2-18 (decided 2026-12-19): the resolver counts each request that carries the gateway's proof, once, whether
    /// it verifies or not, and no other. A server that calls this API with the gateway token and no proof (the
    /// gateway's own settings poll is such a request) and a request where no gateway stands in front (Layout A) are
    /// never counted; a proof that does not verify counts in the share and in the total. And only on a request whose
    /// gateway token the check verified (R2-24): a caller that reaches an exempt path directly with a proof of its
    /// own is not counted. Deliberate break: a proof counted without that mark; red.
    /// </summary>
    [Fact]
    public void TheResolver_CountsEachRequestThatCarriesAProof_Once_AndNoOther()
    {
        var services = new ServiceCollection().AddTestClientAddressResolver().BuildServiceProvider();
        var counter = services.GetRequiredService<GatewayProofCounter>();
        HttpContext Request(Action<HttpRequest>? shape = null, bool fromTheGateway = true)
        {
            var context = new DefaultHttpContext { RequestServices = services };
            context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.20");
            shape?.Invoke(context.Request);
            if (fromTheGateway)
            {
                context.Features.Set(GatewayTokenVerified.Instance);
            }

            return context;
        }

        var server = Request(request =>
        {
            request.Headers["X-Gateway-Token"] = "the gateway token";
            request.Headers[ForwardedForProof.CoveredHeaderName] = "203.0.113.9";
        });
        server.ResolveClientAddress().Provenance.Should().Be(ClientAddressProvenance.Socket);
        Request().ResolveClientAddress().Provenance.Should().Be(ClientAddressProvenance.Socket);
        counter.LastTenMinutes().Should().Be((0, 0), "a request without a proof is never counted");

        var proven = Request(request => request.ForwardedFor("203.0.113.10"));
        proven.ResolveClientAddress().Provenance.Should().Be(ClientAddressProvenance.Gateway);
        proven.ResolveClientAddress();
        counter.LastTenMinutes().Should().Be((0, 1), "a request is counted once, however many readers resolve it");

        var failing = Request(request =>
        {
            request.Headers[ForwardedForProof.CoveredHeaderName] = "203.0.113.11";
            request.Headers[ForwardedForProof.HeaderName] = "not the gateway's proof";
        });
        failing.ResolveClientAddress().Provenance.Should().Be(ClientAddressProvenance.Socket);
        counter.LastTenMinutes().Should().Be((1, 2), "a proof that does not verify counts in the share and in the total");

        var direct = Request(
            request =>
            {
                request.Headers[ForwardedForProof.CoveredHeaderName] = "203.0.113.12";
                request.Headers[ForwardedForProof.HeaderName] = "a caller's own proof";
            },
            fromTheGateway: false);
        direct.ResolveClientAddress().Provenance.Should().Be(ClientAddressProvenance.Socket);
        counter.LastTenMinutes().Should().Be((1, 2), "a request whose gateway token was not verified is not counted");
    }

    /// <summary>
    /// R2-24: the gateway check marks a request as the gateway's only once its token verifies; an exempt path, and
    /// every request while the check is off, passes on unmarked. Deliberate break: exempt paths marked too; red.
    /// </summary>
    [Fact]
    public async Task TheGatewayCheck_MarksARequest_OnlyOnceItsTokenVerifies()
    {
        async Task<bool> Marked(string path, string? token, bool checkOn = true)
        {
            var marked = false;
            var check = new GatewayTokenValidationMiddleware(
                context =>
                {
                    marked = context.Features.Get<GatewayTokenVerified>() is not null;
                    return Task.CompletedTask;
                },
                TestRefusalTally.New(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<GatewayTokenValidationMiddleware>.Instance);
            var context = new DefaultHttpContext();
            context.Request.Path = path;
            if (token is not null)
            {
                context.Request.Headers["X-Gateway-Token"] = token;
            }

            await check.InvokeAsync(context, TestHelpers.CreateOptions(new GatewaySettings
            {
                ValidationEnabled = checkOn,
                ExpectedToken = "the gateway token",
                ExemptPaths = ["/health"],
            }));
            return marked;
        }

        (await Marked("/api/v1/users", "the gateway token")).Should().BeTrue();
        (await Marked("/health", null)).Should().BeFalse("an exempt path passes before any token is read");
        (await Marked("/health", "the gateway token")).Should().BeFalse("an exempt path is never checked");
        (await Marked("/api/v1/users", null, checkOn: false)).Should().BeFalse("with the check off nothing is verified");
    }

    /// <summary>
    /// R2-24 end to end, through the gateway check and the resolver together: a junk proof sent directly to an exempt
    /// path is not counted, and a request whose gateway token verified, with a proof that fails, is counted, in the
    /// share and in the total. Deliberate break: a proof counted without the mark; red.
    /// </summary>
    [Fact]
    public async Task AProof_IsCountedOnlyOnARequestTheGatewayCheckVerified()
    {
        var services = new ServiceCollection().AddTestClientAddressResolver().BuildServiceProvider();
        var counter = services.GetRequiredService<GatewayProofCounter>();
        var check = new GatewayTokenValidationMiddleware(
            context =>
            {
                // What any reader of the client address on that path does.
                context.ResolveClientAddress();
                return Task.CompletedTask;
            },
            TestRefusalTally.New(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GatewayTokenValidationMiddleware>.Instance);
        async Task Arrive(string path, string? token)
        {
            var context = new DefaultHttpContext { RequestServices = services };
            context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.20");
            context.Request.Path = path;
            if (token is not null)
            {
                context.Request.Headers["X-Gateway-Token"] = token;
            }

            context.Request.Headers[ForwardedForProof.CoveredHeaderName] = "203.0.113.13";
            context.Request.Headers[ForwardedForProof.HeaderName] = "not the gateway's proof";
            await check.InvokeAsync(context, TestHelpers.CreateOptions(new GatewaySettings
            {
                ValidationEnabled = true,
                ExpectedToken = "the gateway token",
                ExemptPaths = ["/health"],
            }));
        }

        await Arrive("/health", token: null);
        await Arrive("/health", token: "a caller's guess");
        counter.LastTenMinutes().Should().Be((0, 0), "a junk proof sent directly to an exempt path is not counted");

        await Arrive("/api/v1/users", token: "the gateway token");
        counter.LastTenMinutes().Should().Be((1, 1), "a request whose gateway token verified is counted, its failing proof in the share");
    }

    [Fact]
    public void OnlyTheResolver_FeedsTheShare()
    {
        var feeds = ApiSourceScan.ProductionSources()
            .SelectMany(source => Regex.Matches(ProgramText.BlankComments(source.Source), @"\.CountProof\(")
                .Select(_ => Path.GetRelativePath(ApiSourceScan.SolutionDirectory(), source.File).Replace('\\', '/')))
            .ToList();

        feeds.Should().Equal(["Auth_API/Common/ClientAddressResolver.cs"],
            "every reader asks the resolver, which counts a request once; a second feed would count it twice");
    }

    [Fact]
    public void TheContributorAndItsCounter_AreRegistered()
    {
        var program = ProgramText.WithoutComments("Auth_API");

        program.Should().MatchRegex(
            @"builder\.Services\.AddSingleton<GatewayProofCounter>\(\);\s*" +
            @"builder\.Services\.AddSingleton<IGatewayProofCounts>\(sp => sp\.GetRequiredService<GatewayProofCounter>\(\)\);\s*" +
            @"builder\.Services\.AddSingleton<ISecurityPostureContributor, ClientIpPostureContributor>\(\);\s*" +
            @"builder\.Services\.AddHostedService<SecurityPostureCheck>\(\);",
            "one counter for the process, read by the posture that the posture check runs");
        program.Should().MatchRegex(
            @"sp\.GetRequiredService<TimeProvider>\(\),\s*sp\.GetRequiredService<GatewayProofCounter>\(\)\)\);",
            "the resolver feeds that counter");
        program.Should().MatchRegex(
            @"builder\.Services\.AddSingleton\(new ForwardedForTrustInForce\(forwardedForTrust\)\);",
            "the posture reports the trust the resolver was built with");
    }
}
