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
/// <item><c>clientip.socket-share</c>, Warning: of at least twenty requests that carried an API Gateway proof in
/// the last ten minutes, more than a fifth carried one that does not verify, so each was counted on the address of
/// its connection (<see cref="GatewayProofCounter"/>). A request without a proof is never counted, so a server that
/// calls this API with the gateway token leaves the line silent; where the gateway check is off (Layout A), no gateway
/// sends proofs, so the line is not written at all.</item>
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
        "Security posture clientip.socket-share: {Failed} of {Total} requests that carried an API Gateway proof in " +
        "the last ten minutes carried one that does not verify, so each was counted and recorded on the address of " +
        "its connection, the gateway's own: every client behind the gateway shares that allowance. Most often the " +
        "gateway and this API hold different forwarding keys, as between the two restarts after a rotation: restart " +
        "both on the same secrets file. Otherwise something between them appends to the forwarded-for header. " +
        "Requests without a proof, such as servers that call this API with the gateway token, and requests whose " +
        "gateway token was not verified are not counted, and where the gateway check is off this line is not written";

    private const string OkTemplate =
        "Security posture clientip: no finding (the gateway check, the exempt paths, the forwarded-for trust and the " +
        "share of gateway proofs that do not verify)";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IEnvironmentInfo _environment;
    private readonly GatewayProofCounter _proofs;
    private readonly ForwardedForTrustInForce _trust;

    public ClientIpPostureContributor(
        IServiceScopeFactory scopeFactory,
        IEnvironmentInfo environment,
        GatewayProofCounter proofs,
        ForwardedForTrustInForce trust)
    {
        _scopeFactory = scopeFactory;
        _environment = environment;
        _proofs = proofs;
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

        // More than a fifth: 21 of 100 is a finding, 20 of 100 is not. Not read where the gateway check is off
        // (Layout A): no gateway sends proofs there, so a proof there is a caller's.
        var (failed, total) = _proofs.LastTenMinutes();
        if (gateway.ValidationEnabled && total >= GatewayProofCounter.MinimumCounted && failed * 5 > total)
        {
            reasons.Add("clientip.socket-share");
            lines.Add(new SecurityPostureLine(LogLevel.Warning, SocketShareTemplate, [failed, total]));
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
