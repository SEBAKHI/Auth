using Auth.Domain.Enums;

namespace Auth.Infrastructure.Security;

/// <summary>
/// How the client addresses the limits counted on were learned over the last ten minutes (OI-332 PR 2, IP8),
/// for the posture line <c>clientip.socket-share</c>.
/// </summary>
/// <remarks>
/// <para>
/// Fed where a policy that counts on the address reads it, never in the resolver: the resolver answers every
/// reader, the API Gateway's own settings poll and an internal endpoint included, and no limit counts those.
/// </para>
/// <para>
/// Kept in <see cref="TenMinuteCounts"/>, the window <c>BotDefenseVerdictCounts</c> keeps too, so its size does not
/// grow with the request rate. Per process, and lost with it.
/// </para>
/// </remarks>
public sealed class ClientAddressProvenanceCounter
{
    /// <summary>The window the share is read over.</summary>
    public static readonly TimeSpan Window = TenMinuteCounts.Window;

    /// <summary>Fewer counted addresses than this in the window say nothing, as for the bot check's spike.</summary>
    public const int MinimumCounted = 20;

    // Two counts per minute: the addresses from the connection, and all of them.
    private readonly TenMinuteCounts _counts;

    public ClientAddressProvenanceCounter(TimeProvider timeProvider)
    {
        _counts = new TenMinuteCounts(timeProvider, width: 2);
    }

    /// <summary>Counts one address a limit counted on, and whether it came from the connection.</summary>
    public void Count(ClientAddressProvenance provenance) =>
        _counts.Add(provenance == ClientAddressProvenance.Socket ? 1 : 0, 1);

    /// <summary>The addresses counted in the last ten minutes (this one and the nine before it), and how many were the connection's.</summary>
    public (int Socket, int Total) LastTenMinutes()
    {
        var sums = _counts.Sum();
        return (sums[0], sums[1]);
    }
}
