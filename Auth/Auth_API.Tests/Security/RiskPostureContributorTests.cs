using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Security;
using Auth.Domain.Constants;
using Auth.Infrastructure.IpIntelligence;
using Auth.Infrastructure.Security;
using Auth_API.Tests.Authentication.SignInRisk;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Security;

/// <summary>
/// S25 PR B (AD4, B9, ARR-0778): <c>risk.ip-data</c> says which pair is loaded, with both
/// database types and build dates, and is Weak (a Warning line) whenever the country and
/// network of a sign-in are unknown for want of data: no folder in Production, no valid pair,
/// or a pair older than 40 days. It asks to be evaluated again on its own, so a pair that ages
/// past its limit is stated without a reload.
/// </summary>
/// <remarks>Deliberate breaks: report an empty folder in Production as Ok; drop the age check; drop ReevaluateEvery. Each red.</remarks>
public sealed class RiskPostureContributorTests : IDisposable
{
    private static readonly DateOnly Month = new(2026, 12, 1);
    private static readonly DateTime Built = new(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc);

    private readonly IpDataTestFolder _folder = new();
    private readonly RiskSettings _settings = new();

    public void Dispose() => _folder.Dispose();

    private async Task<SecurityPosture> Evaluate(
        bool production, Func<DbIpIntelligence, IpDataState>? install = null, DateTimeOffset? now = null)
    {
        var clock = new FixedTimeProvider(now ?? new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
        var intelligence = new DbIpIntelligence(TestHelpers.CreateOptions(_settings), clock);
        if (install is not null)
        {
            intelligence.Install(install(intelligence));
        }

        var environment = Mock.Of<IEnvironmentInfo>(e => e.IsProduction == production);
        return await new RiskPostureContributor(intelligence, TestHelpers.CreateOptions(_settings), environment, clock)
            .EvaluateAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ALoadedPair_IsOk_WithBothTypesAndDates()
    {
        _settings.DataDirectory = _folder.Path;
        _folder.WritePair(Month, Built);

        var posture = await Evaluate(true, _ => IpDataLoader.LoadNewest(_folder.Path, new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero)));

        posture.Level.Should().Be(SecurityPostureLevel.Ok);
        var line = posture.Lines.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Information);
        line.Arguments.Should().Equal(RiskSignalCodes.IpData, "2026-12", "DBIP-Country-Lite", "2026-12-01", "DBIP-ASN-Lite (compat=GeoLite2-ASN)", "2026-12-01");
    }

    [Fact]
    public async Task NoFolderInProduction_IsWeak()
    {
        var posture = await Evaluate(true);

        posture.Level.Should().Be(SecurityPostureLevel.Weak, "the posture stays Warning while the folder is empty (ARR-0778)");
        posture.Lines.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);
    }

    [Fact]
    public async Task NoFolderOutsideProduction_IsOk()
    {
        (await Evaluate(false)).Level.Should().Be(SecurityPostureLevel.Ok);
    }

    [Fact]
    public async Task AFolderWithNoValidPair_IsWeak_AndSaysWhy()
    {
        _settings.DataDirectory = _folder.Path;

        var posture = await Evaluate(false, _ => IpDataLoader.LoadNewest(_folder.Path, DateTimeOffset.UtcNow));

        posture.Level.Should().Be(SecurityPostureLevel.Weak);
        posture.Lines.Single().Arguments.Should().Contain("no month has both files");
    }

    [Fact]
    public async Task APairOlderThanFortyDays_IsWeak()
    {
        _settings.DataDirectory = _folder.Path;
        _folder.WritePair(Month, Built);

        var posture = await Evaluate(
            false,
            _ => IpDataLoader.LoadNewest(_folder.Path, new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero)),
            now: new DateTimeOffset(Built.AddDays(41)));

        posture.Level.Should().Be(SecurityPostureLevel.Weak);
        posture.State.Should().StartWith("weak|stale");
    }

    [Fact]
    public async Task BeforeTheFirstLoad_IsLoading_NotWeak()
    {
        _settings.DataDirectory = _folder.Path;

        var posture = await Evaluate(true);

        posture.Level.Should().Be(SecurityPostureLevel.Ok);
        posture.State.Should().Be("pending");
    }

    [Fact]
    public void ItIsEvaluatedAgainOnItsOwn()
    {
        ISecurityPostureContributor contributor = new RiskPostureContributor(
            new DbIpIntelligence(TestHelpers.CreateOptions(_settings), TimeProvider.System),
            TestHelpers.CreateOptions(_settings), Mock.Of<IEnvironmentInfo>(), TimeProvider.System);

        contributor.Name.Should().Be("risk.ip-data");
        contributor.ReevaluateEvery.Should().NotBeNull().And.BeLessThanOrEqualTo(TimeSpan.FromHours(1),
            "a pair ages past forty days with no reload, and a download lands in the background");
    }
}
