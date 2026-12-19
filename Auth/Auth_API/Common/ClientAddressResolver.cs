using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Infrastructure.Security;
using Auth.Shared.Http;

namespace Auth_API.Common;

/// <summary>
/// The one source of a request's client address (OI-332): every limit that counts per network, every
/// sign-in attempt and every audit row reads the address here, never a header or the socket itself.
/// </summary>
public interface IClientAddressResolver
{
    /// <summary>The request's client address and where it was learned, computed once per request.</summary>
    ClientAddress Resolve(HttpContext context);
}

/// <summary>
/// Computes the client address of a request from what the request proves, whatever
/// <c>Gateway:ValidationEnabled</c> and <c>Gateway:ExemptPaths</c> say (OI-332).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><see cref="ClientAddressProvenance.Gateway"/>: the request carries one <c>X-Forwarded-For</c>
/// value and one <see cref="ForwardedForProof.HeaderName"/> value, and the proof verifies under the
/// forwarding key. The address is that value, canonical (<see cref="ClientAddressText"/>); a value that is
/// not one address leaves the request on its connection's address, with a warning.</item>
/// <item>A proof that is present and does not verify: the connection's address, with a warning of its own
/// that names its three causes. The gateway removes every copy a client sends, so only the gateway writes
/// the header.</item>
/// <item><see cref="ClientAddressProvenance.Unverified"/>: under <see cref="ForwardedForTrust.Legacy"/>
/// alone, a request without a valid proof is counted on the first entry its <c>X-Forwarded-For</c> states,
/// as before OI-332.</item>
/// <item><see cref="ClientAddressProvenance.Socket"/>: everything else, the connection's own address,
/// canonical. Its <c>X-Forwarded-For</c> is ignored, so no caller chooses the address it is counted on: not
/// a client where no gateway stands in front, not a server that holds the gateway token.</item>
/// </list>
/// Each request that carries a proof and whose gateway token the check verified (<see cref="GatewayTokenVerified"/>)
/// is counted once in <see cref="GatewayProofCounter"/>, verified or not, for <c>clientip.socket-share</c> and the
/// Secret keys page's restart notice; any other request never is (OI-332 PR 2, decided 2026-12-19). The API's <c>UseForwardedHeaders</c> takes <c>X-Forwarded-Proto</c> alone, so the
/// connection's address is the socket's peer. Each warning is written at most once per
/// <see cref="WarningInterval"/>: its first occurrence at once, and the occurrences after it summed into the line written with the first occurrence
/// once the interval has passed. A burst followed by silence therefore writes its first request alone: a line
/// says the condition happens, and how often since the last line, never a tally of the last five minutes.
/// Neither warning ever writes a header value, the key or a proof.
/// </remarks>
public sealed class ClientAddressResolver : IClientAddressResolver
{
    /// <summary>The shortest time between two lines of the same warning; the requests between are counted.</summary>
    public static readonly TimeSpan WarningInterval = TimeSpan.FromMinutes(5);

    private readonly ForwardedForProof? _proof;
    private readonly ForwardedForTrust _trust;
    private readonly GatewayProofCounter _proofCounts;
    private readonly IntervalCounter _unreadableAddresses;
    private readonly IntervalCounter _failedProofs;

    /// <param name="proof">The forwarding key's proof; null when no key is configured, and then every request is counted on its connection.</param>
    /// <param name="trust">Read once at startup (<c>Gateway:ForwardedForTrust</c>).</param>
    /// <param name="logger">Receives the two warnings.</param>
    /// <param name="timeProvider">Spaces the warnings.</param>
    /// <param name="proofCounts">Counts each request that carries a proof, and whether it verified.</param>
    public ClientAddressResolver(
        ForwardedForProof? proof,
        ForwardedForTrust trust,
        ILogger<ClientAddressResolver> logger,
        TimeProvider timeProvider,
        GatewayProofCounter proofCounts)
    {
        _proof = proof;
        _trust = trust;
        _proofCounts = proofCounts;
        // A valid proof means the value arrived as the gateway signed it, so the gateway itself sent a value
        // that is not one address: something changed in what its forwarding transform writes.
        _unreadableAddresses = new IntervalCounter(timeProvider, count => logger.LogWarning(
            "{Count} request(s) since the last report carried a valid gateway proof of an X-Forwarded-For value " +
            "that is not one client address; each was counted and recorded on the address of its connection. The " +
            "gateway signs the value it sends, so it sent that value: its forwarding transform must set the one " +
            "address it observed, where appending would keep a caller's entries in front of it.",
            count));
        _failedProofs = new IntervalCounter(timeProvider, count => logger.LogWarning(
            "{Count} request(s) since the last report carried an X-Gateway-Forwarded-For-Proof that does not verify; " +
            "each was counted and recorded on the address of its connection. One of three causes: the gateway and " +
            "this API hold different forwarding keys (the key changed between the two restarts, or the gateway " +
            "reads another secrets file: restart both on the same file); something between the gateway and this " +
            "API appends to X-Forwarded-For, to the gateway's line or as a line of its own; or a caller that holds " +
            "the gateway token and reaches this API directly sends the header, since the gateway removes every copy a " +
            "client sends.",
            count));
    }

    /// <inheritdoc />
    public ClientAddress Resolve(HttpContext context)
    {
        if (context.Features.Get<ResolvedClientAddress>() is { } resolved)
        {
            return resolved.Address;
        }

        var address = Compute(context);
        context.Features.Set(new ResolvedClientAddress(address));
        return address;
    }

    private ClientAddress Compute(HttpContext context)
    {
        var headers = context.Request.Headers;
        var proofs = headers[ForwardedForProof.HeaderName];
        if (proofs.Count > 0)
        {
            var forwardedFor = headers[ForwardedForProof.CoveredHeaderName];
            var stated = forwardedFor.Count == 1 ? forwardedFor[0] : null;
            var verified = _proof is not null
                && proofs.Count == 1
                && stated is not null
                && _proof.Verifies(stated, proofs[0]);

            // Once per request, since Resolve computes once: the share of proofs that do not verify. Only on a
            // request the gateway check verified as the gateway's (R2-24), so a direct caller's proof never counts.
            var fromTheGateway = context.Features.Get<GatewayTokenVerified>() is not null;
            if (fromTheGateway)
            {
                _proofCounts.CountProof(verified);
            }
            if (verified)
            {
                if (ClientAddressText.TryCanonicalize(stated, out var address))
                {
                    return new ClientAddress(address, ClientAddressProvenance.Gateway);
                }

                _unreadableAddresses.Count();
                return SocketAddress(context);
            }

            // The warning blames the two hosts' keys: like the share, it hears only the gateway's requests, so a
            // caller on an exempt path cannot raise it (review of #234).
            if (fromTheGateway)
            {
                _failedProofs.Count();
            }
        }

        return _trust == ForwardedForTrust.Legacy ? FirstStatedAddress(context) : SocketAddress(context);
    }

    /// <summary>Legacy only: the first entry the request states, unverified, else its connection's address.</summary>
    private static ClientAddress FirstStatedAddress(HttpContext context)
    {
        var first = context.Request.Headers[ForwardedForProof.CoveredHeaderName].FirstOrDefault()?.Split(',')[0];
        return ClientAddressText.TryCanonicalize(first, out var stated)
            ? new ClientAddress(stated, ClientAddressProvenance.Unverified)
            : SocketAddress(context);
    }

    private static ClientAddress SocketAddress(HttpContext context) =>
        new(
            ClientAddressText.TryCanonicalize(context.Connection.RemoteIpAddress?.ToString(), out var socket) ? socket : null,
            ClientAddressProvenance.Socket);

    /// <summary>The request's address once computed: every later reader of the same request gets it.</summary>
    private sealed record ResolvedClientAddress(ClientAddress Address);

    /// <summary>
    /// Counts occurrences and reports them at most once per <see cref="WarningInterval"/>: the first at once;
    /// those after it are held, and reported as one count with the first occurrence after the interval. Held
    /// occurrences are never reported by the clock alone, so a burst followed by silence reports one.
    /// </summary>
    private sealed class IntervalCounter(TimeProvider clock, Action<long> report)
    {
        private readonly Lock _gate = new();
        private long _unreported;
        private DateTimeOffset _nextReport = DateTimeOffset.MinValue;

        public void Count()
        {
            long count;
            lock (_gate)
            {
                _unreported++;
                var now = clock.GetUtcNow();
                if (now < _nextReport)
                {
                    return;
                }

                count = _unreported;
                _unreported = 0;
                _nextReport = now + WarningInterval;
            }

            report(count);
        }
    }
}

/// <summary>
/// The request's client address for code that cannot take <see cref="IClientAddressResolver"/> by
/// injection: rate-limit policies, the refusal writer and the controllers' base class.
/// </summary>
public static class ClientAddressHttpContextExtensions
{
    /// <summary>The request's client address (<see cref="IClientAddressResolver"/>), computed once per request.</summary>
    public static ClientAddress ResolveClientAddress(this HttpContext context) =>
        context.RequestServices.GetRequiredService<IClientAddressResolver>().Resolve(context);
}
