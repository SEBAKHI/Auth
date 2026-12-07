using System.Globalization;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Security;
using Auth.Domain.Constants;
using Auth.Infrastructure.IpIntelligence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth.Infrastructure.Security;

/// <summary>
/// The posture of the IP data behind the sign-in comparison (S25, AD4, <c>risk.ip-data</c>):
/// which pair is loaded, its two database types and build dates, or why none is usable.
/// </summary>
/// <remarks>
/// <para>
/// Ok: a pair loaded, both databases no older than 40 days, written with both types and dates,
/// which is how an operator learns the files are the ones the code expects. Also Ok outside
/// Production with no folder configured.
/// </para>
/// <para>
/// Weak (a Warning line): no folder in Production (ARR-0778: the posture stays Warning while
/// it is empty), the folder missing, no valid pair in it, or the loaded pair older than 40
/// days. In each case the country and network of a sign-in are unknown, and nothing else
/// says so.
/// </para>
/// <para>
/// Re-evaluated on its own every <see cref="ReevaluateEvery"/>: a pair ages past 40 days with
/// no reload, and a download installs a new one in the background.
/// </para>
/// </remarks>
public sealed class RiskPostureContributor : ISecurityPostureContributor
{
    private const string EmptyInProductionTemplate =
        "{EventCode}: Risk:DataDirectory is empty, so the country and network of a sign-in are never compared. Set it to a folder the server can write and the web server does not serve";
    private const string EmptyTemplate =
        "{EventCode}: Risk:DataDirectory is empty: no IP data, the country and network of a sign-in are not compared";
    private const string PendingTemplate =
        "{EventCode}: the IP data is loading";
    private const string UnavailableTemplate =
        "{EventCode}: no usable IP data, so the country and network of a sign-in are unknown: {Problem}";
    private const string StaleTemplate =
        "{EventCode}: the IP data of {Month} is older than {MaxAgeDays} days (country built {CountryBuiltAt}, network built {AsnBuiltAt}), so the country and network of a sign-in are unknown. Check the server can reach the download, or place the current files in the folder";
    private const string LoadedTemplate =
        "{EventCode}: IP data of {Month} loaded: country database '{CountryType}' built {CountryBuiltAt}, network database '{AsnType}' built {AsnBuiltAt}";

    private readonly DbIpIntelligence _intelligence;
    private readonly IOptionsMonitor<RiskSettings> _settings;
    private readonly IEnvironmentInfo _environment;
    private readonly TimeProvider _timeProvider;

    public RiskPostureContributor(
        DbIpIntelligence intelligence,
        IOptionsMonitor<RiskSettings> settings,
        IEnvironmentInfo environment,
        TimeProvider timeProvider)
    {
        _intelligence = intelligence;
        _settings = settings;
        _environment = environment;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public string Name => RiskSignalCodes.IpData;

    /// <inheritdoc />
    public TimeSpan? ReevaluateEvery => TimeSpan.FromMinutes(15);

    /// <inheritdoc />
    public Task<SecurityPosture> EvaluateAsync(CancellationToken cancellationToken)
    {
        var folder = _settings.CurrentValue.DataDirectory?.Trim() ?? string.Empty;
        var state = _intelligence.State;

        if (folder.Length == 0)
        {
            return Task.FromResult(_environment.IsProduction
                ? Weak("empty-in-production", "risk.ip-data: no folder", EmptyInProductionTemplate)
                : Ok("empty", EmptyTemplate));
        }

        if (state.Status == IpDataStatus.Pending
            || state.Status == IpDataStatus.Off
            || !DbIpIntelligence.SameFolder(state.Directory, folder))
        {
            return Task.FromResult(Ok("pending", PendingTemplate));
        }

        if (state.Pair is not { } pair)
        {
            var problem = state.Problem ?? "no month has both files";
            return Task.FromResult(Weak($"unavailable|{problem}", $"risk.ip-data: {problem}", UnavailableTemplate, problem));
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var month = pair.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var countryBuilt = pair.CountryBuiltAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var asnBuilt = pair.AsnBuiltAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (now - pair.CountryBuiltAt > IpDataFiles.MaxAge || now - pair.AsnBuiltAt > IpDataFiles.MaxAge)
        {
            return Task.FromResult(Weak(
                $"stale|{month}",
                $"risk.ip-data: the data of {month} is older than {IpDataFiles.MaxAge.TotalDays:0} days",
                StaleTemplate,
                month, (int)IpDataFiles.MaxAge.TotalDays, countryBuilt, asnBuilt));
        }

        return Task.FromResult(new SecurityPosture(
            SecurityPostureLevel.Ok,
            [],
            [new SecurityPostureLine(LogLevel.Information, LoadedTemplate,
                [RiskSignalCodes.IpData, month, pair.CountryType, countryBuilt, pair.AsnType, asnBuilt])],
            $"ok|{month}|{pair.CountryType}|{countryBuilt}|{pair.AsnType}|{asnBuilt}"));
    }

    private static SecurityPosture Ok(string state, string template) => new(
        SecurityPostureLevel.Ok,
        [],
        [new SecurityPostureLine(LogLevel.Information, template, [RiskSignalCodes.IpData])],
        state);

    private static SecurityPosture Weak(string state, string reason, string template, params object?[] arguments) => new(
        SecurityPostureLevel.Weak,
        [reason],
        [new SecurityPostureLine(LogLevel.Warning, template, [RiskSignalCodes.IpData, .. arguments])],
        $"weak|{state}");
}
