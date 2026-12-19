using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth.Infrastructure.Security;

/// <summary>
/// Where this API's client addresses come from (OI-332 PR 2, IP8): four lines, each named for what it finds.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>clientip.gateway-validation-off</c>, Critical outside Development: the gateway check is off. Its text
/// names the documented layout without a gateway, where that is on purpose, so it reads as a setting to confirm,
/// not as an attack.</item>
/// <item><c>clientip.exempt-path-overlap</c>, Critical: the effective exempt-path list, from any layer, exempts
/// a path under <c>/api/</c> (<see cref="GatewaySettings.ExemptsApiPaths"/>).</item>
/// <item><c>clientip.legacy-trust</c>, Warning: the forwarded-for trust this process runs with is Legacy
/// (<see cref="ForwardedForTrustInForce"/>, read at startup, not the file's value after a reload).</item>
/// <item><c>clientip.socket-share</c>, Warning: more than a fifth of the addresses the limits counted in the
/// last ten minutes came from the connection, not from a gateway proof (<see cref="ClientAddressProvenanceCounter"/>).</item>
/// </list>
/// Read the way the gateway check reads its settings: a snapshot in a scope of its own. Re-evaluated every
/// minute, so the share follows the traffic; a line is written when its state changes.
/// </remarks>
public sealed class ClientIpPostureContributor : ISecurityPostureContributor
{
    /// <summary>How often the share is read again.</summary>
    public static readonly TimeSpan Cadence = TimeSpan.FromMinutes(1);

    private const string ValidationOffTemplate =
        "Security posture clientip.gateway-validation-off: Gateway:ValidationEnabled is false, so this API admits " +
        "requests that did not come through the API Gateway. Where no gateway stands in front (Layout A), the " +
        "deployment guide sets it so on purpose: there are no gateway limits, and this API's own limits alone apply, " +
        "each counted on the connection's address. Behind a gateway (Layout B) it means that anyone who reaches this " +
        "API directly goes around the gateway: set it back to true";

    private const string ExemptPathOverlapTemplate =
        "Security posture clientip.exempt-path-overlap: Gateway:ExemptPaths holds {Entries}, which exempts paths " +
        "under /api/ from the gateway check, so a caller that reaches this API directly is admitted there without " +
        "the gateway. Exempt only paths outside /api/, such as /health";

    private const string LegacyTrustTemplate =
        "Security posture clientip.legacy-trust: this process runs with Gateway:ForwardedForTrust Legacy, read at its " +
        "start, so a request without a valid API Gateway proof is counted and recorded on the first address its " +
        "forwarded-for header states, which any caller can forge. Set it back to GatewayProof and restart; " +
        "SUNSET(S15) removes Legacy";

    private const string SocketShareTemplate =
        "Security posture clientip.socket-share: {Socket} of {Total} client addresses the limits counted in the last " +
        "ten minutes came from the connection, not from an API Gateway proof. Servers that call this API directly " +
        "with the gateway token are counted on their own address, which is expected. Beyond them, behind the gateway " +
        "its proof does not arrive: the two hosts hold different forwarding keys (then the Warning about a proof that " +
        "does not verify appears too), or callers reach this API directly. Where no gateway stands in front " +
        "(Layout A), every address comes from the connection";

    private const string OkTemplate =
        "Security posture clientip: no finding (the gateway check, the exempt paths, the forwarded-for trust and the " +
        "share of addresses from the connection)";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IEnvironmentInfo _environment;
    private readonly ClientAddressProvenanceCounter _provenance;
    private readonly ForwardedForTrustInForce _trust;

    public ClientIpPostureContributor(
        IServiceScopeFactory scopeFactory,
        IEnvironmentInfo environment,
        ClientAddressProvenanceCounter provenance,
        ForwardedForTrustInForce trust)
    {
        _scopeFactory = scopeFactory;
        _environment = environment;
        _provenance = provenance;
        _trust = trust;
    }

    /// <inheritdoc />
    public string Name => "clientip";

    /// <inheritdoc />
    public TimeSpan? ReevaluateEvery => Cadence;

    /// <inheritdoc />
    public Task<SecurityPosture> EvaluateAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var gateway = scope.ServiceProvider.GetRequiredService<IOptionsSnapshot<GatewaySettings>>().Value;

        var reasons = new List<string>();
        var lines = new List<SecurityPostureLine>();
        var state = new List<string>();

        if (!gateway.ValidationEnabled && !_environment.IsDevelopment)
        {
            reasons.Add("clientip.gateway-validation-off");
            lines.Add(new SecurityPostureLine(LogLevel.Critical, ValidationOffTemplate, []));
            state.Add("validation-off");
        }

        var overlapping = gateway.ExemptPaths.Where(GatewaySettings.ExemptsApiPaths).ToList();
        if (overlapping.Count > 0)
        {
            reasons.Add("clientip.exempt-path-overlap");
            lines.Add(new SecurityPostureLine(LogLevel.Critical, ExemptPathOverlapTemplate, [string.Join(", ", overlapping)]));
            state.Add("exempt-path-overlap:" + string.Join(",", overlapping));
        }

        if (_trust.Trust == ForwardedForTrust.Legacy)
        {
            reasons.Add("clientip.legacy-trust");
            lines.Add(new SecurityPostureLine(LogLevel.Warning, LegacyTrustTemplate, []));
            state.Add("legacy-trust");
        }

        // More than a fifth: 21 of 100 is a finding, 20 of 100 is not.
        var (socket, total) = _provenance.LastTenMinutes();
        if (total >= ClientAddressProvenanceCounter.MinimumCounted && socket * 5 > total)
        {
            reasons.Add("clientip.socket-share");
            lines.Add(new SecurityPostureLine(LogLevel.Warning, SocketShareTemplate, [socket, total]));
            state.Add("socket-share");
        }

        if (lines.Count == 0)
        {
            lines.Add(new SecurityPostureLine(LogLevel.Information, OkTemplate, []));
        }

        return Task.FromResult(new SecurityPosture(
            reasons.Count == 0 ? SecurityPostureLevel.Ok : SecurityPostureLevel.Weak,
            reasons,
            lines,
            state.Count == 0 ? "ok" : string.Join("|", state)));
    }
}
