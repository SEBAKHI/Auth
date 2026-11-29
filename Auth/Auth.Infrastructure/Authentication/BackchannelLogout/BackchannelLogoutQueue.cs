using System.Threading.Channels;
using Auth.Application.Interfaces;
using Microsoft.Extensions.Logging;

namespace Auth.Infrastructure.Authentication.BackchannelLogout;

/// <summary>
/// The in-memory queue of back-channel logout notices (OI-155 PR B2): bounded, so a mass event
/// cannot grow memory without limit, and never blocking its writer, which is the request that
/// ended the sessions. <see cref="BackchannelLogoutSender"/> is its one reader.
/// </summary>
public sealed class BackchannelLogoutQueue : IBackchannelLogoutQueue
{
    private readonly Channel<BackchannelLogoutNotice> _channel;
    private readonly BackchannelLogoutCounters _counters;
    private readonly ILogger<BackchannelLogoutQueue> _logger;

    public BackchannelLogoutQueue(
        BackchannelLogoutOptions options,
        BackchannelLogoutCounters counters,
        ILogger<BackchannelLogoutQueue> logger)
    {
        // Wait, not one of the Drop modes: with Wait, TryWrite answers false when the queue is
        // full instead of dropping in silence, so every dropped notice is logged and counted.
        _channel = Channel.CreateBounded<BackchannelLogoutNotice>(new BoundedChannelOptions(options.QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
        _counters = counters;
        _logger = logger;
    }

    /// <summary>The sender's end of the queue.</summary>
    public ChannelReader<BackchannelLogoutNotice> Reader => _channel.Reader;

    /// <inheritdoc />
    public bool TryEnqueue(BackchannelLogoutNotice notice)
    {
        if (_channel.Writer.TryWrite(notice))
        {
            return true;
        }

        // Counted every time, written once per summary interval and application (review F5): this
        // runs inside the request that ended the sessions, and a mass end would write a line each.
        var droppedSoFar = _counters.Dropped(notice.ApplicationId);
        if (_counters.FirstThisInterval(BackchannelLogoutCounters.Kinds.QueueFull, notice.ApplicationId))
        {
            _logger.LogWarning(
                "Back-channel logout queue full: the notice for session {SessionId} of application {ApplicationId} is dropped ({DroppedCount} dropped since start); the application learns at its next refresh, and further drops until the next summary are counted there, not written",
                notice.SessionId, notice.ApplicationId, droppedSoFar);
        }

        return false;
    }
}
