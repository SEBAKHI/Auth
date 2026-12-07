using System.Globalization;
using System.Text.RegularExpressions;

namespace Auth.Infrastructure.IpIntelligence;

/// <summary>The two IP data files: which database each is.</summary>
public enum IpDataKind
{
    /// <summary>The country file (<c>dbip-country-lite-YYYY-MM.mmdb</c>).</summary>
    Country,

    /// <summary>The network file (<c>dbip-asn-lite-YYYY-MM.mmdb</c>): the autonomous system of an address.</summary>
    Asn,
}

/// <summary>
/// The names, months and source of the IP data files (S25, AD4, AD13): DB-IP's free "Lite"
/// country and ASN databases, published monthly under CC BY 4.0, read in MaxMind's format.
/// </summary>
/// <remarks>
/// The host and the path pattern are constants of the code, never settings: a configurable
/// source would let whoever edits the settings make the server download, and load, any file.
/// </remarks>
public static partial class IpDataFiles
{
    /// <summary>Where the files are downloaded from. Fixed.</summary>
    public static readonly Uri DownloadBase = new("https://download.db-ip.com/free/");

    /// <summary>The newest a pair may be before its lookups answer unknown.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(40);

    /// <summary>
    /// The hour (UTC) of a month's first day from which that month's files are expected:
    /// before it, last month's pair is the one to hold.
    /// </summary>
    public const int FirstDayHourUtc = 12;

    /// <summary>
    /// The day of the month from which a missing current file is a failure: before it the
    /// publisher may simply not have released it yet.
    /// </summary>
    public const int MissingIsFailureFromDay = 3;

    /// <summary>The file name of one database for one month, as published and as stored.</summary>
    public static string FileName(IpDataKind kind, DateOnly month) =>
        string.Create(CultureInfo.InvariantCulture, $"dbip-{Slug(kind)}-lite-{month:yyyy-MM}.mmdb");

    /// <summary>The address of one database's compressed file for one month.</summary>
    public static Uri DownloadUri(IpDataKind kind, DateOnly month) => new(DownloadBase, FileName(kind, month) + ".gz");

    /// <summary>
    /// The month whose pair should be held at <paramref name="nowUtc"/>: this month, except
    /// before noon (UTC) on its first day, when it is last month.
    /// </summary>
    public static DateOnly TargetMonth(DateTimeOffset nowUtc)
    {
        var utc = nowUtc.UtcDateTime;
        var month = new DateOnly(utc.Year, utc.Month, 1);
        return utc.Day == 1 && utc.Hour < FirstDayHourUtc ? month.AddMonths(-1) : month;
    }

    /// <summary>Reads a stored file's kind and month back from its name; false for any other file.</summary>
    public static bool TryParse(string fileName, out IpDataKind kind, out DateOnly month)
    {
        var match = NamePattern().Match(fileName);
        kind = default;
        month = default;
        if (!match.Success)
        {
            return false;
        }

        kind = match.Groups["kind"].Value == "country" ? IpDataKind.Country : IpDataKind.Asn;
        month = new DateOnly(
            int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups["month"].Value, CultureInfo.InvariantCulture),
            1);
        return true;
    }

    private static string Slug(IpDataKind kind) => kind == IpDataKind.Country ? "country" : "asn";

    [GeneratedRegex(@"^dbip-(?<kind>country|asn)-lite-(?<year>\d{4})-(?<month>0[1-9]|1[0-2])\.mmdb$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
