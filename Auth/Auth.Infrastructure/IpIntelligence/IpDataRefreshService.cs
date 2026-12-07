using System.Threading.Channels;
using Auth.Application.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth.Infrastructure.IpIntelligence;

/// <summary>
/// Keeps the IP data current in the background (S25, AD13, ARR-0804): one refresh at start,
/// one every 24 hours, and one whenever <c>Risk:DataDirectory</c> changes. Never on a sign-in.
/// </summary>
/// <remarks>
/// One catch per cycle: a fault ends that cycle with one Error line and the next one runs
/// on time. Only the host's stop ends the loop.
/// </remarks>
public sealed class IpDataRefreshService : BackgroundService
{
    /// <summary>The time between two refreshes when nothing changes.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    private readonly IpDataRefresher _refresher;
    private readonly IOptionsMonitor<RiskSettings> _settings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<IpDataRefreshService> _logger;
    private readonly Channel<bool> _folderChanged = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public IpDataRefreshService(
        IpDataRefresher refresher,
        IOptionsMonitor<RiskSettings> settings,
        TimeProvider timeProvider,
        ILogger<IpDataRefreshService> logger)
    {
        _refresher = refresher;
        _settings = settings;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the startup path: loading a file copies it into memory.
        await Task.Yield();

        // A value the binder cannot read (a mistyped number in the file) must not stop the host:
        // the cycle below meets it inside its own catch and writes it.
        var folder = CurrentFolder();
        using var subscription = _settings.OnChange(changed =>
        {
            var next = changed.DataDirectory?.Trim() ?? string.Empty;
            if (!string.Equals(Interlocked.Exchange(ref folder, next), next, StringComparison.Ordinal))
            {
                _folderChanged.Writer.TryWrite(true);
            }
        });

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _refresher.RefreshAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The IP data refresh cycle failed; the data loaded before stays");
            }

            try
            {
                await WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private string CurrentFolder()
    {
        try
        {
            return _settings.CurrentValue.DataDirectory?.Trim() ?? string.Empty;
        }
        catch (InvalidOperationException)
        {
            return string.Empty;
        }
    }

    private async Task WaitAsync(CancellationToken stoppingToken)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var changed = _folderChanged.Reader.WaitToReadAsync(wait.Token).AsTask();
        var timer = Task.Delay(Interval, _timeProvider, wait.Token);
        await Task.WhenAny(changed, timer);
        wait.Cancel();
        stoppingToken.ThrowIfCancellationRequested();
        _folderChanged.Reader.TryRead(out _);
    }
}
