using Microsoft.Extensions.Logging;

namespace Auth.Shared.Diagnostics;

/// <summary>
/// Bounds what refused requests write to the log, one for the process: the first refusal of a kind and a client is
/// written at once, the ones after it are counted, and a minute after the first refusal one line carries each count.
/// </summary>
/// <remarks>
/// A kind and a client are named by this system, never by a value the sender chooses. No clock runs while nothing
/// is refused. What is still counted is written when the host stops; a crash loses the running minute's counts.
/// </remarks>
public sealed class RefusalTally : IDisposable
{
    /// <summary>How long refusals are counted before their count is written.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>How many clients a minute names; every one after them is counted with the others of its kind.</summary>
    public const int MaxNamed = 100;

    private const string OtherClients = "other clients";

    private readonly Lock _gate = new();
    private readonly ILogger<RefusalTally> _logger;
    private readonly ITimer _minute;
    private Dictionary<(string Refusal, string Client), long> _more = [];

    public RefusalTally(TimeProvider time, ILogger<RefusalTally> logger)
    {
        _logger = logger;
        _minute = time.CreateTimer(_ => WriteCounts(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Whether the caller writes this refusal's line now; when not, it is counted.</summary>
    /// <param name="refusal">The kind of refusal, as the count's line names it.</param>
    /// <param name="client">The person or the network that was refused, as the count's line names it.</param>
    public bool IsFirst(string refusal, string client)
    {
        lock (_gate)
        {
            if (!_more.ContainsKey((refusal, client)))
            {
                if (_more.Count < MaxNamed)
                {
                    _more.Add((refusal, client), 0);
                    if (_more.Count == 1)
                    {
                        _minute.Change(Interval, Timeout.InfiniteTimeSpan);
                    }

                    return true;
                }

                client = OtherClients;
            }

            _more[(refusal, client)] = _more.GetValueOrDefault((refusal, client)) + 1;
            return false;
        }
    }

    /// <summary>Writes what is still counted.</summary>
    public void Dispose()
    {
        _minute.Dispose();
        WriteCounts();
    }

    private void WriteCounts()
    {
        Dictionary<(string Refusal, string Client), long> counted;
        lock (_gate)
        {
            (counted, _more) = (_more, []);
        }

        foreach (var ((refusal, client), more) in counted.Where(entry => entry.Value > 0))
        {
            _logger.LogWarning("{Refusal}: {Count} more within a minute, {Client}", refusal, more, client);
        }
    }
}
