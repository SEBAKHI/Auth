using System.IO.Compression;
using System.Net;
using Auth.Application.Configuration;
using Auth.Domain.Constants;
using Auth.Infrastructure.IpIntelligence;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Authentication.SignInRisk;

/// <summary>
/// S25 PR B (AD13, TS5): the monthly download of the IP data. A fixed host, the UTC month, a
/// file not yet published early in the month is no failure, a download lands under a name of
/// its own and is checked before it replaces anything, a failure keeps what is loaded, and a
/// failure is written at most once a day. The network is a fake handler; the files are
/// generated (T-B5).
/// </summary>
/// <remarks>
/// Deliberate breaks: build the address from a setting (the host case is red: there is no
/// setting to read, and the request must name the fixed host); treat a 404 on day 1 as a
/// failure (red); download straight to the final name (the temporary-name case is red); drop
/// the decompressed-size bound (the bomb case is red); drop the once-a-day throttle (red).
/// </remarks>
public sealed class IpDataRefreshServiceTests : IDisposable
{
    private static readonly DateOnly December = new(2026, 12, 1);
    private static readonly DateOnly November = new(2026, 11, 1);

    private readonly IpDataTestFolder _folder = new();
    private readonly CapturingLogger<IpDataRefresher> _log = new();
    private readonly FakeDownloads _network = new();
    private readonly RiskSettings _settings;
    private AdjustableClock _clock = new(new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero));

    public IpDataRefreshServiceTests() => _settings = new RiskSettings { DataDirectory = _folder.Path };

    public void Dispose() => _folder.Dispose();

    private (IpDataRefresher Refresher, DbIpIntelligence Intelligence, RecordingDownloadClient Client) Create(
        long maxDecompressedBytes = IpDataDownloadClient.MaxDecompressedBytes)
    {
        var intelligence = new DbIpIntelligence(TestHelpers.CreateOptions(_settings), _clock);
        var client = new RecordingDownloadClient(new HttpClient(_network), _clock, maxDecompressedBytes);
        return (new IpDataRefresher(intelligence, client, TestHelpers.CreateOptions(_settings), _clock, _log), intelligence, client);
    }

    private static byte[] Gzip(byte[] content)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        {
            gzip.Write(content);
        }

        return output.ToArray();
    }

    private void Publish(DateOnly month, DateTime builtAt, string country = "DE", uint asn = 64500)
    {
        _network.Files[IpDataFiles.DownloadUri(IpDataKind.Country, month)] =
            Gzip(MmdbTestDatabase.Country(builtAt).WithCountry("198.51.100.0/24", country).Build());
        _network.Files[IpDataFiles.DownloadUri(IpDataKind.Asn, month)] =
            Gzip(MmdbTestDatabase.Asn(builtAt).WithNetwork("198.51.100.0/24", asn).Build());
    }

    private IReadOnlyList<CapturedLogEntry> FailureLines() =>
        _log.Entries.Where(e => e.Level == LogLevel.Warning && e.Message.StartsWith(RiskSignalCodes.IpDataRefreshFailed, StringComparison.Ordinal)).ToList();

    [Fact]
    public async Task Refresh_AMissingMonth_IsFetchedFromTheFixedHost_AndInstalled()
    {
        Publish(December, new DateTime(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc));
        var (refresher, intelligence, _) = Create();

        await refresher.RefreshAsync(CancellationToken.None);

        _network.Requests.Should().BeEquivalentTo(new[]
        {
            new Uri("https://download.db-ip.com/free/dbip-country-lite-2026-12.mmdb.gz"),
            new Uri("https://download.db-ip.com/free/dbip-asn-lite-2026-12.mmdb.gz"),
        });
        intelligence.State.Pair!.Month.Should().Be(December);
        File.Exists(_folder.FileOf(IpDataKind.Country, December)).Should().BeTrue();
        FailureLines().Should().BeEmpty();
    }

    [Fact]
    public void TheSource_IsNotASetting()
    {
        // Whoever edits the settings must not be able to point the download elsewhere.
        typeof(RiskSettings).GetProperties().Select(p => p.Name)
            .Should().BeEquivalentTo(nameof(RiskSettings.DataDirectory), nameof(RiskSettings.BaselineDays), nameof(RiskSettings.DormancyDays));
        IpDataFiles.DownloadBase.Should().Be(new Uri("https://download.db-ip.com/free/"));
    }

    [Theory]
    [InlineData("2026-12-01T11:59:00Z", "2026-11")]
    [InlineData("2026-12-01T12:00:00Z", "2026-12")]
    [InlineData("2026-11-30T23:30:00-03:00", "2026-11")]
    [InlineData("2026-12-31T23:30:00-05:00", "2026-12")]
    [InlineData("2027-01-15T00:00:00+14:00", "2027-01")]
    public void TargetMonth_IsTheUtcMonth_FromNoonOfItsFirstDay(string now, string expected)
    {
        IpDataFiles.TargetMonth(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture))
            .ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture).Should().Be(expected);
    }

    [Fact]
    public async Task Refresh_NotYetPublishedOnDayTwo_IsNoFailure_AndKeepsThePairLoaded()
    {
        _clock = new AdjustableClock(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
        _folder.WritePair(November, new DateTime(2026, 11, 1, 6, 0, 0, DateTimeKind.Utc));
        var (refresher, intelligence, _) = Create();

        await refresher.RefreshAsync(CancellationToken.None);

        intelligence.State.Pair!.Month.Should().Be(November);
        FailureLines().Should().BeEmpty("the month's file may simply not be released yet");
    }

    [Fact]
    public async Task Refresh_NotYetPublishedOnDayThree_IsAFailure_AndKeepsThePairLoaded()
    {
        _clock = new AdjustableClock(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
        _folder.WritePair(November, new DateTime(2026, 11, 1, 6, 0, 0, DateTimeKind.Utc));
        var (refresher, intelligence, _) = Create();

        await refresher.RefreshAsync(CancellationToken.None);

        intelligence.State.Pair!.Month.Should().Be(November);
        FailureLines().Should().ContainSingle().Which.Message.Should().Contain("dbip-country-lite-2026-12.mmdb");
    }

    [Fact]
    public async Task Refresh_NotYetPublishedWithNothingLoaded_FetchesLastMonth()
    {
        _clock = new AdjustableClock(new DateTimeOffset(2026, 12, 1, 13, 0, 0, TimeSpan.Zero));
        Publish(November, new DateTime(2026, 11, 1, 6, 0, 0, DateTimeKind.Utc));
        var (refresher, intelligence, _) = Create();

        await refresher.RefreshAsync(CancellationToken.None);

        intelligence.State.Pair!.Month.Should().Be(November, "last month's pair is better than none");
        FailureLines().Should().BeEmpty();
    }

    [Fact]
    public async Task Refresh_DownloadsUnderANameOfItsOwn_AndLeavesNoTemporaryBehind()
    {
        Publish(December, new DateTime(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc));
        var (refresher, _, client) = Create();

        await refresher.RefreshAsync(CancellationToken.None);

        client.Destinations.Should().HaveCount(2);
        client.Destinations.Should().OnlyHaveUniqueItems();
        foreach (var destination in client.Destinations)
        {
            Path.GetDirectoryName(destination).Should().Be(_folder.Path, "a rename within one folder replaces the file whole");
            Path.GetFileName(destination).Should().MatchRegex(@"^dbip-(country|asn)-lite-2026-12\.mmdb\.[0-9a-f]{32}\.download$");
        }

        Directory.GetFiles(_folder.Path).Select(Path.GetFileName).Should().BeEquivalentTo(
            "dbip-country-lite-2026-12.mmdb", "dbip-asn-lite-2026-12.mmdb");
    }

    [Fact]
    public async Task Refresh_AValidFileAlreadyInPlace_IsNotFetchedAgain()
    {
        _folder.WritePair(December, new DateTime(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc));
        var (refresher, intelligence, _) = Create();

        await refresher.RefreshAsync(CancellationToken.None);

        _network.Requests.Should().BeEmpty("the owner may place the files by hand, and a valid file is success");
        intelligence.State.Pair!.Month.Should().Be(December);
    }

    [Fact]
    public async Task Refresh_AServerThatFailsTwice_KeepsTheLoadedPair_AndWritesTheFailure()
    {
        _folder.WritePair(November, new DateTime(2026, 11, 1, 6, 0, 0, DateTimeKind.Utc));
        _network.Status = HttpStatusCode.ServiceUnavailable;
        var (refresher, intelligence, _) = Create();

        await refresher.RefreshAsync(CancellationToken.None);

        _network.Requests.Should().HaveCount(2, "one attempt and one retry, no more");
        intelligence.State.Pair!.Month.Should().Be(November);
        FailureLines().Should().ContainSingle().Which.Message.Should().Contain("503");
    }

    [Fact]
    public async Task Refresh_AServerThatFailsOnce_IsRetriedOnce()
    {
        Publish(December, new DateTime(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc));
        _network.FailFirst = 1;
        var (refresher, intelligence, _) = Create();

        await refresher.RefreshAsync(CancellationToken.None);

        intelligence.State.Pair!.Month.Should().Be(December);
        FailureLines().Should().BeEmpty();
    }

    [Fact]
    public async Task Refresh_ARedirect_IsNotFollowed()
    {
        _folder.WritePair(November, new DateTime(2026, 11, 1, 6, 0, 0, DateTimeKind.Utc));
        _network.Status = HttpStatusCode.Found;
        var (refresher, intelligence, _) = Create();

        await refresher.RefreshAsync(CancellationToken.None);

        _network.Requests.Should().ContainSingle("a redirect is an answer without the file, not a retry");
        intelligence.State.Pair!.Month.Should().Be(November);
        FailureLines().Should().ContainSingle().Which.Message.Should().Contain("302");
    }

    [Fact]
    public async Task Refresh_ADecompressionBomb_IsRefused_AndNothingIsLeftOnDisk()
    {
        _folder.WritePair(November, new DateTime(2026, 11, 1, 6, 0, 0, DateTimeKind.Utc));
        _network.Files[IpDataFiles.DownloadUri(IpDataKind.Country, December)] = Gzip(new byte[64 * 1024]);
        var (refresher, intelligence, _) = Create(maxDecompressedBytes: 32 * 1024);

        await refresher.RefreshAsync(CancellationToken.None);

        FailureLines().Should().ContainSingle().Which.Message.Should().Contain("larger than");
        intelligence.State.Pair!.Month.Should().Be(November);
        Directory.GetFiles(_folder.Path, "*.download").Should().BeEmpty();
        File.Exists(_folder.FileOf(IpDataKind.Country, December)).Should().BeFalse();
    }

    [Fact]
    public async Task Refresh_ADownloadOfTheWrongType_IsRefusedBeforeItReplacesAnything()
    {
        _folder.WritePair(November, new DateTime(2026, 11, 1, 6, 0, 0, DateTimeKind.Utc));
        Publish(December, new DateTime(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc));
        _network.Files[IpDataFiles.DownloadUri(IpDataKind.Asn, December)] =
            Gzip(new MmdbTestDatabase("DBIP-ASN-Lite", new DateTime(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc))
                .WithNetwork("198.51.100.0/24", 1).Build());
        var (refresher, intelligence, _) = Create();

        await refresher.RefreshAsync(CancellationToken.None);

        intelligence.State.Pair!.Month.Should().Be(November);
        FailureLines().Should().ContainSingle().Which.Message.Should().Contain("'DBIP-ASN-Lite'");
        File.Exists(_folder.FileOf(IpDataKind.Asn, December)).Should().BeFalse();
        Directory.GetFiles(_folder.Path, "*.download").Should().BeEmpty();
    }

    [Fact]
    public async Task Refresh_FailuresAreWrittenAtMostOnceADay()
    {
        _network.Status = HttpStatusCode.InternalServerError;
        var (refresher, _, _) = Create();

        await refresher.RefreshAsync(CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(23));
        await refresher.RefreshAsync(CancellationToken.None);
        FailureLines().Should().HaveCount(1);

        _clock.Advance(TimeSpan.FromHours(1));
        await refresher.RefreshAsync(CancellationToken.None);
        FailureLines().Should().HaveCount(2, "a failure that lasts is written again the next day");
    }

    [Fact]
    public async Task Refresh_AfterANewPair_RemovesOlderMonths_AndKeepsTheLoadedOne()
    {
        _folder.WritePair(new DateOnly(2026, 10, 1), new DateTime(2026, 10, 1, 6, 0, 0, DateTimeKind.Utc));
        _folder.WritePair(November, new DateTime(2026, 11, 1, 6, 0, 0, DateTimeKind.Utc));
        Publish(December, new DateTime(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc));
        var (refresher, _, _) = Create();

        await refresher.RefreshAsync(CancellationToken.None);

        Directory.GetFiles(_folder.Path).Select(Path.GetFileName).Should().BeEquivalentTo(
            "dbip-country-lite-2026-12.mmdb", "dbip-asn-lite-2026-12.mmdb");
    }

    [Fact]
    public async Task Refresh_NoFolderConfigured_LoadsNothingAndFetchesNothing()
    {
        _settings.DataDirectory = "";
        var (refresher, intelligence, _) = Create();

        await refresher.RefreshAsync(CancellationToken.None);

        intelligence.State.Status.Should().Be(IpDataStatus.Off);
        _network.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Refresh_AFolderThatDoesNotExist_IsAFailure()
    {
        _settings.DataDirectory = Path.Combine(_folder.Path, "missing");
        var (refresher, intelligence, _) = Create();

        await refresher.RefreshAsync(CancellationToken.None);

        intelligence.State.Status.Should().Be(IpDataStatus.Unavailable);
        FailureLines().Should().ContainSingle();
        _network.Requests.Should().BeEmpty();
    }

    /// <summary>The download client as production builds it, remembering where it was told to write.</summary>
    private sealed class RecordingDownloadClient(HttpClient http, TimeProvider clock, long maxDecompressedBytes)
        : IpDataDownloadClient(http, clock, TimeSpan.FromMilliseconds(10), maxDecompressedBytes)
    {
        public List<string> Destinations { get; } = [];

        public override Task<IpDataDownloadResult> DownloadAsync(Uri source, string destination, CancellationToken cancellationToken)
        {
            Destinations.Add(destination);
            return base.DownloadAsync(source, destination, cancellationToken);
        }
    }

    /// <summary>The publisher: the files it holds, 404 for the rest; or one status for everything.</summary>
    private sealed class FakeDownloads : HttpMessageHandler
    {
        public Dictionary<Uri, byte[]> Files { get; } = [];

        public List<Uri> Requests { get; } = [];

        public HttpStatusCode? Status { get; set; }

        public int FailFirst { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            if (FailFirst > 0)
            {
                FailFirst--;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            }

            if (Status is { } status)
            {
                var response = new HttpResponseMessage(status);
                if (status == HttpStatusCode.Found)
                {
                    response.Headers.Location = new Uri("https://elsewhere.example.com/file.gz");
                }

                return Task.FromResult(response);
            }

            return Task.FromResult(Files.TryGetValue(request.RequestUri!, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>A clock that stands still between moves; its timers are the system's.</summary>
    private sealed class AdjustableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
