using Auth.Application.Interfaces;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Auth.Infrastructure.Authentication.BackchannelLogout;

/// <summary>
/// Drains the back-channel logout queue (OI-155 PR B2): resolves each notice, then delivers it in
/// its application's lane. A lane runs at most
/// <see cref="BackchannelLogoutOptions.MaxConcurrentSendsPerApplication"/> deliveries at once, and
/// keeps the rest waiting in order, so a receiver that hangs slows its own application only: the
/// next application's notice starts at once (amendment A-D1). Every request, whatever its lane,
/// also takes one of the <see cref="BackchannelLogoutOptions.MaxConcurrentSends"/> send slots.
/// </summary>
/// <remarks>
/// <para>
/// Best effort, in memory (ADR 0007): what is queued or waiting when the process stops is lost, and
/// the applications learn at their next refresh. The notices waiting in lanes are bounded by
/// <see cref="BackchannelLogoutOptions.QueueCapacity"/> as well, and one application's by
/// <see cref="BackchannelLogoutOptions.MaxWaitingPerApplication"/>, so memory stays bounded however
/// slowly a receiver answers, and one receiver cannot use up the room of the others; past either a
/// notice is dropped, logged and counted.
/// </para>
/// <para>
/// Writes one Information summary line per application per
/// <see cref="BackchannelLogoutOptions.SummaryInterval"/> with the counts delivered, refused,
/// failed, dropped and skipped, only when one of them is above zero (owner decision D-B2-2 (a)).
/// A state that repeats for every notice (the switch off, a full lane) writes its own line once
/// per interval; the summary carries the count (review F5).
/// </para>
/// </remarks>
public sealed class BackchannelLogoutSender : BackgroundService
{
    private readonly BackchannelLogoutQueue _queue;
    private readonly BackchannelLogoutTargetResolver _resolver;
    private readonly BackchannelLogoutDelivery _delivery;
    private readonly BackchannelLogoutCounters _counters;
    private readonly BackchannelLogoutOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<BackchannelLogoutSender> _logger;
    private readonly Dictionary<Guid, Lane> _lanes = [];
    private readonly object _gate = new();
    private int _waiting;

    public BackchannelLogoutSender(
        BackchannelLogoutQueue queue,
        BackchannelLogoutTargetResolver resolver,
        BackchannelLogoutDelivery delivery,
        BackchannelLogoutCounters counters,
        BackchannelLogoutOptions options,
        TimeProvider timeProvider,
        ILogger<BackchannelLogoutSender> logger)
    {
        _queue = queue;
        _resolver = resolver;
        _delivery = delivery;
        _counters = counters;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var summaries = WriteSummariesAsync(stoppingToken);

        try
        {
            await foreach (var notice in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await DispatchAsync(notice, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // One notice's failure (most often the database, while resolving it) never
                    // stops the sender: the next notice is read as usual.
                    _logger.LogWarning(ex,
                        "Back-channel logout: the notice for session {SessionId} could not be sent; the application learns at its next refresh",
                        notice.SessionId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown: what is still queued is lost, by design.
        }

        await summaries;
    }

    private async Task DispatchAsync(BackchannelLogoutNotice notice, CancellationToken stoppingToken)
    {
        if (!_delivery.Enabled)
        {
            // Skipped, not lost: switching off is the rollback, and it writes one line per summary
            // interval, not one per sign-out (review F5).
            _counters.Skipped(notice.ApplicationId);
            if (_counters.FirstThisInterval(BackchannelLogoutCounters.Kinds.SwitchedOff, null))
            {
                _logger.LogInformation(
                    "Back-channel logout is switched off: notices are skipped, from the one for session {SessionId}; the summary counts them",
                    notice.SessionId);
            }

            return;
        }

        var target = await _resolver.ResolveAsync(notice, stoppingToken);
        if (target is null)
        {
            return;
        }

        bool start;
        lock (_gate)
        {
            if (!_lanes.TryGetValue(target.ApplicationId, out var lane))
            {
                lane = new Lane();
                _lanes[target.ApplicationId] = lane;
            }

            if (lane.Running < _options.MaxConcurrentSendsPerApplication)
            {
                lane.Running++;
                start = true;
            }
            else if (_waiting < _options.QueueCapacity && lane.Waiting.Count < _options.MaxWaitingPerApplication)
            {
                lane.Waiting.Enqueue(target);
                _waiting++;
                start = false;
            }
            else
            {
                var droppedSoFar = _counters.Dropped(target.ApplicationId);
                if (_counters.FirstThisInterval(BackchannelLogoutCounters.Kinds.LaneFull, target.ApplicationId))
                {
                    _logger.LogWarning(
                        "Back-channel logout: too many notices wait for their receivers; the notice for session {SessionId} of application {ApplicationId} is dropped ({DroppedCount} dropped since start), and further drops until the next summary are counted there, not written",
                        target.SessionId, target.ApplicationId, droppedSoFar);
                }

                return;
            }
        }

        if (start)
        {
            _ = RunLaneAsync(target, stoppingToken);
        }
    }

    /// <summary>Delivers <paramref name="first"/>, then whatever waits in its lane, one at a time.</summary>
    private async Task RunLaneAsync(BackchannelLogoutTarget first, CancellationToken stoppingToken)
    {
        // Off the reader's own continuation: the next notice is read while this one is delivered.
        await Task.Yield();

        var current = first;
        while (current is not null)
        {
            try
            {
                await _delivery.DeliverAsync(current, stoppingToken);
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                // Shutdown, whatever surfaced it (a cancelled wait, or a disposed send slot once
                // the container is torn down): what waits in this lane is lost, by design, and
                // is not logged once per notice.
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Back-channel logout to application {ApplicationId} for session {SessionId} failed unexpectedly",
                    current.ApplicationId, current.SessionId);
            }

            lock (_gate)
            {
                var lane = _lanes[current.ApplicationId];
                if (lane.Waiting.TryDequeue(out var next))
                {
                    _waiting--;
                    current = next;
                }
                else
                {
                    lane.Running--;
                    current = null;
                }
            }
        }
    }

    private async Task WriteSummariesAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(_options.SummaryInterval, _timeProvider);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                foreach (var (applicationId, delivered, refused, failed, dropped, skipped) in _counters.Drain())
                {
                    _logger.LogInformation(
                        "Back-channel logout summary for application {ApplicationId}: {Delivered} delivered, {Refused} refused, {Failed} failed, {Dropped} dropped, {Skipped} skipped (switched off, or the application no longer registered)",
                        applicationId, delivered, refused, failed, dropped, skipped);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private sealed class Lane
    {
        public int Running;
        public Queue<BackchannelLogoutTarget> Waiting { get; } = new();
    }
}
