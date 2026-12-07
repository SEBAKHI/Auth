using MaxMind.GeoIP2;

namespace Auth.Infrastructure.IpIntelligence;

/// <summary>
/// One month's two databases, loaded together and swapped together: a lookup reads both
/// from the same pair, never one from each of two months.
/// </summary>
/// <remarks>
/// The readers hold a copy of their file in memory (<c>FileAccessMode.Memory</c>): nothing
/// keeps the files open, so the next month's download can replace them on Windows too, and
/// a lookup never touches the disk. A replaced pair is disposed by the refresher a minute or
/// more after the swap, never at once: a lookup that took it a moment before the swap finishes
/// on it.
/// </remarks>
public sealed record IpDataPair(
    string Directory,
    DateOnly Month,
    DatabaseReader Country,
    DatabaseReader Asn)
{
    /// <summary>The country database's own description of its type.</summary>
    public string CountryType => Country.Metadata.DatabaseType;

    /// <summary>The network database's own description of its type.</summary>
    public string AsnType => Asn.Metadata.DatabaseType;

    /// <summary>When the country database was built (UTC).</summary>
    public DateTime CountryBuiltAt => Country.Metadata.BuildDate;

    /// <summary>When the network database was built (UTC).</summary>
    public DateTime AsnBuiltAt => Asn.Metadata.BuildDate;
}

/// <summary>Where the IP data stands.</summary>
public enum IpDataStatus
{
    /// <summary>Not loaded yet: the first load has not finished since the process started or the folder changed.</summary>
    Pending,

    /// <summary>No folder is configured: nothing is loaded, on purpose.</summary>
    Off,

    /// <summary>A pair is loaded.</summary>
    Loaded,

    /// <summary>A folder is configured and no valid pair could be loaded from it.</summary>
    Unavailable,
}

/// <summary>
/// What is loaded, from which folder, and why nothing is when nothing is. Immutable: a new
/// state replaces the old one in a single reference write.
/// </summary>
/// <param name="Status">Where the data stands.</param>
/// <param name="Directory">The folder this state was loaded from; empty when none.</param>
/// <param name="Pair">The loaded pair, when <paramref name="Status"/> is <see cref="IpDataStatus.Loaded"/>.</param>
/// <param name="Problem">Why no pair is loaded, or what was refused; no secret and no address in it.</param>
public sealed record IpDataState(IpDataStatus Status, string Directory, IpDataPair? Pair, string? Problem)
{
    /// <summary>The state at start: nothing known yet.</summary>
    public static IpDataState Pending { get; } = new(IpDataStatus.Pending, string.Empty, null, null);

    /// <summary>No folder configured.</summary>
    public static IpDataState Off { get; } = new(IpDataStatus.Off, string.Empty, null, null);
}
