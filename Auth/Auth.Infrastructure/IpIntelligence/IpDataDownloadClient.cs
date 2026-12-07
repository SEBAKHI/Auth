using System.IO.Compression;
using System.Net;
using System.Net.Http;

namespace Auth.Infrastructure.IpIntelligence;

/// <summary>What one download came to.</summary>
public enum IpDataDownloadOutcome
{
    /// <summary>The file was written, decompressed, to the destination.</summary>
    Downloaded,

    /// <summary>The publisher has no such file (404): not yet released, or withdrawn.</summary>
    NotFound,

    /// <summary>Anything else: a refused answer, a timeout, a file too large. Nothing usable was written.</summary>
    Failed,
}

/// <summary>The outcome of one download, with the reason when it failed (no address, no secret).</summary>
public sealed record IpDataDownloadResult(IpDataDownloadOutcome Outcome, string? Problem = null);

/// <summary>
/// Fetches one compressed IP data file from the fixed publisher and writes it decompressed
/// (S25, AD13). A typed client: no redirect is followed, no cookie kept, nothing decompressed
/// by the handler; the gzip stream is read here, so its size can be bounded.
/// </summary>
/// <remarks>
/// <para>
/// One budget of <see cref="Budget"/> covers both attempts. The second attempt is made once,
/// after a short pause, only for what may pass: the connection failed or broke, or the server
/// answered 5xx. A 404, another 4xx, a file too large or a budget spent end at once.
/// </para>
/// <para>
/// Two bounds keep a hostile or broken answer from filling the disk, or the memory the file
/// is later loaded into: <see cref="MaxCompressedBytes"/> read from the network, and
/// <see cref="MaxDecompressedBytes"/> written (a decompression bomb stops at the bound).
/// </para>
/// </remarks>
public class IpDataDownloadClient
{
    /// <summary>The whole time one file may take, both attempts included.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);

    /// <summary>The pause before the one retry.</summary>
    public static readonly TimeSpan RetryPause = TimeSpan.FromSeconds(2);

    /// <summary>The most read from the network for one file.</summary>
    public const long MaxCompressedBytes = 64L * 1024 * 1024;

    /// <summary>The most written for one file once decompressed: the loader's own bound.</summary>
    public const long MaxDecompressedBytes = IpDataLoader.MaxFileBytes;

    private readonly HttpClient _http;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _retryPause;
    private readonly long _maxDecompressedBytes;

    public IpDataDownloadClient(HttpClient http, TimeProvider timeProvider)
        : this(http, timeProvider, RetryPause, MaxDecompressedBytes)
    {
    }

    /// <summary>For tests: a shorter pause and a smaller bound, so neither costs seconds or megabytes.</summary>
    internal IpDataDownloadClient(HttpClient http, TimeProvider timeProvider, TimeSpan retryPause, long maxDecompressedBytes)
    {
        _http = http;
        _timeProvider = timeProvider;
        _retryPause = retryPause;
        _maxDecompressedBytes = maxDecompressedBytes;
    }

    /// <summary>
    /// Downloads <paramref name="source"/> and writes it, decompressed, to
    /// <paramref name="destination"/>, which must not exist. A partial file is left for the
    /// caller to delete (it owns the name). Never throws for the download's own failures;
    /// only the caller's cancellation passes.
    /// </summary>
    public virtual async Task<IpDataDownloadResult> DownloadAsync(
        Uri source, string destination, CancellationToken cancellationToken)
    {
        using var budget = new CancellationTokenSource(Budget, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);

        try
        {
            try
            {
                return await DownloadOnceAsync(source, destination, linked.Token);
            }
            catch (RetryableDownloadException)
            {
                if (File.Exists(destination))
                {
                    File.Delete(destination);
                }

                await Task.Delay(_retryPause, _timeProvider, linked.Token);
                return await DownloadOnceAsync(source, destination, linked.Token);
            }
        }
        catch (RetryableDownloadException ex)
        {
            return Failed(ex.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed($"no complete answer within {Budget.TotalSeconds:0} s");
        }
        catch (FileTooLargeException ex)
        {
            return Failed(ex.Message);
        }
        catch (InvalidDataException ex)
        {
            return Failed($"the file is not valid gzip ({ex.GetType().Name})");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed($"the file could not be written ({ex.GetType().Name})");
        }
    }

    private static IpDataDownloadResult Failed(string problem) => new(IpDataDownloadOutcome.Failed, problem);

    private async Task<IpDataDownloadResult> DownloadOnceAsync(Uri source, string destination, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new RetryableDownloadException($"the request failed ({ex.HttpRequestError})");
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new IpDataDownloadResult(IpDataDownloadOutcome.NotFound);
            }

            if ((int)response.StatusCode >= 500)
            {
                throw new RetryableDownloadException($"the server answered {(int)response.StatusCode}");
            }

            if (response.StatusCode != HttpStatusCode.OK)
            {
                // A redirect lands here too: the handler follows none.
                return Failed($"the server answered {(int)response.StatusCode}");
            }

            try
            {
                await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var bounded = new BoundedReadStream(body, MaxCompressedBytes);
                await using var gzip = new GZipStream(bounded, CompressionMode.Decompress);
                await using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await CopyBoundedAsync(gzip, file, _maxDecompressedBytes, cancellationToken);
            }
            catch (HttpIOException ex)
            {
                throw new RetryableDownloadException($"the transfer broke ({ex.HttpRequestError})");
            }

            return new IpDataDownloadResult(IpDataDownloadOutcome.Downloaded);
        }
    }

    private static async Task CopyBoundedAsync(Stream source, Stream destination, long max, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > max)
            {
                throw new FileTooLargeException($"the decompressed file is larger than {max} bytes");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    private sealed class RetryableDownloadException(string message) : Exception(message);

    private sealed class FileTooLargeException(string message) : Exception(message);

    /// <summary>A read-only view of a stream that fails once more than a set number of bytes were read.</summary>
    private sealed class BoundedReadStream(Stream inner, long max) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Count(int read)
        {
            _read += read;
            return _read > max ? throw new FileTooLargeException($"the compressed file is larger than {max} bytes") : read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
