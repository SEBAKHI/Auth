using Auth.Application.Security;

namespace Auth.Infrastructure.Security;

/// <summary>
/// The requests that carried the API Gateway's proof over the last ten minutes, and how many of those proofs did
/// not verify (OI-332 PR 2, IP8; decided 2026-12-19): for the posture line <c>clientip.socket-share</c> and the
/// Secret keys page's restart notice.
/// </summary>
/// <remarks>
/// <para>
/// Fed by the client-address resolver, once per request, for a request that carries the proof header and whose
/// gateway token the gateway check verified, whether or not the proof verifies. No other request is counted: a
/// server that calls this API directly with the gateway token and no proof, every request where no gateway stands
/// in front (Layout A), the gateway's own settings poll, a caller that reaches an exempt path directly. So the
/// numbers say whether the gateway's proofs verify, and nothing else.
/// </para>
/// <para>Kept in <see cref="TenMinuteCounts"/>, so its size does not grow with the request rate. Per process, and lost with it.</para>
/// </remarks>
public sealed class GatewayProofCounter : IGatewayProofCounts
{
    /// <summary>The window the share is read over.</summary>
    public static readonly TimeSpan Window = TenMinuteCounts.Window;

    /// <summary>Fewer proofs than this in the window say nothing, as for the bot check's spike.</summary>
    public const int MinimumCounted = 20;

    // Two counts per minute: the proofs that did not verify, and all of them.
    private readonly TenMinuteCounts _counts;

    public GatewayProofCounter(TimeProvider timeProvider)
    {
        _counts = new TenMinuteCounts(timeProvider, width: 2);
    }

    /// <summary>Counts one request that carried the gateway's proof, and whether the proof verified.</summary>
    public void CountProof(bool verified) => _counts.Add(verified ? 0 : 1, 1);

    /// <inheritdoc />
    public (int Failed, int Total) LastTenMinutes()
    {
        var sums = _counts.Sum();
        return (sums[0], sums[1]);
    }
}
