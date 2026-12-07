using System.Globalization;
using System.Net;
using MaxMind.Db;
using MaxMind.GeoIP2;

namespace Auth.Infrastructure.IpIntelligence;

/// <summary>
/// Opens and checks the IP data files (S25, AD4). Runs in the background only: at start, when
/// the folder changes and after a download; never on a sign-in.
/// </summary>
public static class IpDataLoader
{
    /// <summary>
    /// The largest file loaded: each database is copied into memory, so a file of any size
    /// dropped into the folder must not become any amount of memory. The real files are a
    /// small fraction of this.
    /// </summary>
    public const long MaxFileBytes = 128L * 1024 * 1024;

    // Looked up once per file at load, to learn whether the library itself accepts the
    // file's type: it refuses a type before it looks at the address, so a documentation
    // address (RFC 5737) serves. A file the library refuses would otherwise only fail at the
    // first sign-in.
    private static readonly IPAddress Probe = IPAddress.Parse("192.0.2.1");

    /// <summary>
    /// Opens one file into memory and checks it is the database it is named for, built no
    /// later than now. Throws <see cref="IpDataRejectedException"/> with the reason otherwise.
    /// </summary>
    public static DatabaseReader Open(string path, IpDataKind kind, DateTimeOffset nowUtc)
    {
        var name = Path.GetFileName(path);
        var length = new FileInfo(path).Length;
        if (length > MaxFileBytes)
        {
            throw new IpDataRejectedException($"{name} is {length} bytes, above the {MaxFileBytes} allowed");
        }

        // Any fault of the reader is a refusal of this file, not of the folder: a damaged
        // metadata field throws the library's DeserializationException, which is none of the
        // database or I/O types, and must still let the month before be tried.
        DatabaseReader reader;
        try
        {
            reader = new DatabaseReader(path, FileAccessMode.Memory);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new IpDataRejectedException($"{name} could not be read as a database: {ex.GetType().Name}", ex);
        }

        try
        {
            var type = reader.Metadata.DatabaseType ?? string.Empty;
            var expected = ExpectedType(kind);
            if (!type.Contains(expected, StringComparison.Ordinal))
            {
                throw new IpDataRejectedException($"{name} has database type '{type}', which is not a '{expected}' database");
            }

            if (reader.Metadata.BuildDate > nowUtc.UtcDateTime)
            {
                throw new IpDataRejectedException(
                    $"{name} was built {reader.Metadata.BuildDate.ToString("O", CultureInfo.InvariantCulture)}, after now");
            }

            try
            {
                // The library refuses a type it does not accept by throwing, not by answering
                // false: one lookup here turns that into a refusal at load.
                _ = kind == IpDataKind.Country
                    ? reader.TryCountry(Probe, out _)
                    : reader.TryAsn(Probe, out _);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new IpDataRejectedException($"{name} (type '{type}') is refused by the reader: {ex.GetType().Name}", ex);
            }

            return reader;
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Loads the newest valid pair in <paramref name="directory"/>: the newest month for which
    /// both files exist and both pass <see cref="Open"/>. A month that fails is skipped for the
    /// one before it; the refusal is reported in the returned state.
    /// </summary>
    public static IpDataState LoadNewest(string directory, DateTimeOffset nowUtc)
    {
        if (!Directory.Exists(directory))
        {
            return new IpDataState(IpDataStatus.Unavailable, directory, null, "the folder does not exist");
        }

        var months = Months(directory);
        var complete = months
            .Where(entry => entry.Value.Contains(IpDataKind.Country) && entry.Value.Contains(IpDataKind.Asn))
            .Select(entry => entry.Key)
            .OrderByDescending(month => month)
            .ToList();

        string? firstRefusal = null;
        foreach (var month in complete)
        {
            DatabaseReader? country = null;
            try
            {
                country = Open(Path.Combine(directory, IpDataFiles.FileName(IpDataKind.Country, month)), IpDataKind.Country, nowUtc);
                var asn = Open(Path.Combine(directory, IpDataFiles.FileName(IpDataKind.Asn, month)), IpDataKind.Asn, nowUtc);
                return new IpDataState(
                    IpDataStatus.Loaded, directory, new IpDataPair(directory, month, country, asn), firstRefusal);
            }
            catch (Exception ex) when (ex is IpDataRejectedException or IOException or UnauthorizedAccessException)
            {
                country?.Dispose();
                firstRefusal ??= ex.Message;
            }
        }

        return new IpDataState(
            IpDataStatus.Unavailable,
            directory,
            null,
            firstRefusal ?? (complete.Count == 0 ? "no month has both files" : null));
    }

    /// <summary>The months present in the folder, with the kinds each has.</summary>
    public static IReadOnlyDictionary<DateOnly, HashSet<IpDataKind>> Months(string directory)
    {
        var months = new Dictionary<DateOnly, HashSet<IpDataKind>>();
        foreach (var path in Directory.EnumerateFiles(directory, "dbip-*-lite-*.mmdb"))
        {
            if (IpDataFiles.TryParse(Path.GetFileName(path), out var kind, out var month))
            {
                if (!months.TryGetValue(month, out var kinds))
                {
                    months[month] = kinds = [];
                }

                kinds.Add(kind);
            }
        }

        return months;
    }

    private static string ExpectedType(IpDataKind kind) => kind == IpDataKind.Country ? "Country" : "GeoLite2-ASN";
}

/// <summary>An IP data file was refused: wrong type, built in the future, too large, unreadable.</summary>
public sealed class IpDataRejectedException : Exception
{
    public IpDataRejectedException(string message) : base(message)
    {
    }

    public IpDataRejectedException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
