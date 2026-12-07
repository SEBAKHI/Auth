using Auth.Application.Configuration;
using Auth.Domain.Constants;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth.Infrastructure.IpIntelligence;

/// <summary>
/// One refresh of the IP data (S25, AD13): load what the folder holds, fetch the month's pair
/// when it is missing, install the newest valid pair, and remove older months. Run by
/// <see cref="IpDataRefreshService"/> at start, every 24 hours, and when the folder changes.
/// </summary>
/// <remarks>
/// <para>
/// A failure never removes what is loaded: the pair in memory stays until a valid newer one
/// replaces it, and its age decides when its lookups turn unknown. A failure is written as
/// <see cref="RiskSignalCodes.IpDataRefreshFailed"/> at most once a day.
/// </para>
/// <para>
/// A file is downloaded to a name of its own (unique per attempt) in the same folder, checked
/// as the loader checks it, and only then renamed onto its final name: a reader never meets
/// half a file, and two processes refreshing at once (an overlapping recycle) cannot write
/// into each other's download. An owner may also drop the two files in the folder by hand,
/// under the published names; a valid file already in place is never fetched again.
/// </para>
/// </remarks>
public class IpDataRefresher
{
    /// <summary>How long a temporary file of an earlier, interrupted download is left before it is removed.</summary>
    public static readonly TimeSpan StaleTemporaryAge = TimeSpan.FromHours(1);

    /// <summary>The shortest gap between two refresh-failed lines.</summary>
    public static readonly TimeSpan FailureLineInterval = TimeSpan.FromDays(1);

    private const string TemporarySuffix = ".download";

    private readonly DbIpIntelligence _intelligence;
    private readonly IpDataDownloadClient _downloader;
    private readonly IOptionsMonitor<RiskSettings> _settings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<IpDataRefresher> _logger;
    private DateTimeOffset? _lastFailureLineAt;

    public IpDataRefresher(
        DbIpIntelligence intelligence,
        IpDataDownloadClient downloader,
        IOptionsMonitor<RiskSettings> settings,
        TimeProvider timeProvider,
        ILogger<IpDataRefresher> logger)
    {
        _intelligence = intelligence;
        _downloader = downloader;
        _settings = settings;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Runs one refresh. Only the caller's cancellation, and faults of the disk itself, leave it.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var directory = _settings.CurrentValue.DataDirectory?.Trim() ?? string.Empty;
        if (directory.Length == 0)
        {
            _intelligence.Install(IpDataState.Off);
            return;
        }

        var now = _timeProvider.GetUtcNow();
        if (!Directory.Exists(directory))
        {
            Install(new IpDataState(IpDataStatus.Unavailable, directory, null, "the folder does not exist"));
            ReportFailure(now, "the folder Risk:DataDirectory names does not exist");
            return;
        }

        RemoveStaleTemporaries(directory, now);
        Load(directory, now);

        var target = IpDataFiles.TargetMonth(now);
        if (_intelligence.State.Pair is { } loaded && loaded.Month >= target)
        {
            RemoveOlderMonths(directory, loaded.Month);
            return;
        }

        var fetch = await FetchMonthAsync(directory, target, now, cancellationToken);
        if (fetch.Outcome == IpDataDownloadOutcome.NotFound && now.UtcDateTime.Day < IpDataFiles.MissingIsFailureFromDay)
        {
            // Not released yet: early in the month that is normal. With nothing loaded at
            // all (a new folder), last month's pair is better than none.
            if (_intelligence.State.Pair is null)
            {
                fetch = await FetchMonthAsync(directory, target.AddMonths(-1), now, cancellationToken);
            }
            else
            {
                return;
            }
        }

        if (fetch.Outcome != IpDataDownloadOutcome.Downloaded)
        {
            ReportFailure(now, fetch.Problem ?? $"the files of {target:yyyy-MM} are not published");
            return;
        }

        Load(directory, now);
        if (_intelligence.State.Pair is { } installed)
        {
            RemoveOlderMonths(directory, installed.Month);
        }
    }

    private void Load(string directory, DateTimeOffset now) => Install(IpDataLoader.LoadNewest(directory, now));

    /// <summary>
    /// Installs <paramref name="state"/>, except that a failed load never removes a pair that
    /// is loaded from the same folder: it keeps serving until its age turns it unknown.
    /// </summary>
    private void Install(IpDataState state)
    {
        if (state.Pair is null
            && _intelligence.State is { Pair: { } current } loaded
            && DbIpIntelligence.SameFolder(current.Directory, state.Directory))
        {
            _intelligence.Install(loaded with { Problem = state.Problem });
            return;
        }

        _intelligence.Install(state);
    }

    /// <summary>
    /// Makes both files of <paramref name="month"/> present and valid: a valid file already in
    /// place is kept without a fetch; any other is downloaded, checked and renamed into place.
    /// </summary>
    private async Task<IpDataDownloadResult> FetchMonthAsync(
        string directory, DateOnly month, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var kind in new[] { IpDataKind.Country, IpDataKind.Asn })
        {
            var target = Path.Combine(directory, IpDataFiles.FileName(kind, month));
            if (IsValid(target, kind, now))
            {
                continue;
            }

            var temporary = Path.Combine(directory, $"{IpDataFiles.FileName(kind, month)}.{Guid.NewGuid():N}{TemporarySuffix}");
            try
            {
                var result = await _downloader.DownloadAsync(IpDataFiles.DownloadUri(kind, month), temporary, cancellationToken);
                if (result.Outcome != IpDataDownloadOutcome.Downloaded)
                {
                    return result.Outcome == IpDataDownloadOutcome.NotFound
                        ? new IpDataDownloadResult(
                            IpDataDownloadOutcome.NotFound,
                            $"{IpDataFiles.FileName(kind, month)} is not published")
                        : result with { Problem = $"{IpDataFiles.FileName(kind, month)}: {result.Problem}" };
                }

                try
                {
                    IpDataLoader.Open(temporary, kind, now).Dispose();
                }
                catch (IpDataRejectedException ex)
                {
                    return new IpDataDownloadResult(IpDataDownloadOutcome.Failed, $"the download was refused: {ex.Message}");
                }

                File.Move(temporary, target, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }

        return new IpDataDownloadResult(IpDataDownloadOutcome.Downloaded);
    }

    private static bool IsValid(string path, IpDataKind kind, DateTimeOffset now)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            IpDataLoader.Open(path, kind, now).Dispose();
            return true;
        }
        catch (Exception ex) when (ex is IpDataRejectedException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Removes the months older than the loaded one: the loaded pair and anything newer stay.</summary>
    private void RemoveOlderMonths(string directory, DateOnly loadedMonth)
    {
        foreach (var path in Directory.EnumerateFiles(directory, "dbip-*-lite-*.mmdb"))
        {
            if (IpDataFiles.TryParse(Path.GetFileName(path), out _, out var month) && month < loadedMonth)
            {
                TryDelete(path);
            }
        }
    }

    private void RemoveStaleTemporaries(string directory, DateTimeOffset now)
    {
        foreach (var path in Directory.EnumerateFiles(directory, "dbip-*-lite-*.mmdb.*" + TemporarySuffix))
        {
            if (now.UtcDateTime - File.GetLastWriteTimeUtc(path) > StaleTemporaryAge)
            {
                TryDelete(path);
            }
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not remove the IP data file {File}", Path.GetFileName(path));
        }
    }

    private void ReportFailure(DateTimeOffset now, string problem)
    {
        if (_lastFailureLineAt is { } last && now - last < FailureLineInterval)
        {
            _logger.LogDebug("The IP data refresh failed again: {Problem}", problem);
            return;
        }

        _lastFailureLineAt = now;
        _logger.LogWarning(
            "{EventCode}: the IP data could not be refreshed, and the data loaded before (if any) stays: {Problem}",
            RiskSignalCodes.IpDataRefreshFailed, problem);
    }
}
