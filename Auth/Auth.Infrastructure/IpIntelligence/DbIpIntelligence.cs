using System.Net;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using MaxMind.GeoIP2;
using Microsoft.Extensions.Options;

namespace Auth.Infrastructure.IpIntelligence;

/// <summary>
/// The country and network of an address from DB-IP's Lite databases, held in memory (S25,
/// AD4). One instance per process; the refresher installs each newly loaded pair.
/// </summary>
/// <remarks>
/// <para>
/// A lookup reads the installed state once and answers from that one pair, so a swap in
/// the middle of it cannot mix two months. It never opens a file, never waits for a load and
/// never calls out (ARR-0804): with nothing installed yet, or the folder changed and not yet
/// reloaded, it answers unknown.
/// </para>
/// <para>
/// Unknown, too: no folder configured (emptying it drops the data at the next lookup, before
/// the background notices), a database older than <see cref="IpDataFiles.MaxAge"/>, an
/// address the database does not hold, and any fault of the reader.
/// </para>
/// </remarks>
public sealed class DbIpIntelligence : IIpIntelligence
{
    private readonly IOptionsMonitor<RiskSettings> _settings;
    private readonly TimeProvider _timeProvider;
    private IpDataState _state = IpDataState.Pending;

    public DbIpIntelligence(IOptionsMonitor<RiskSettings> settings, TimeProvider timeProvider)
    {
        _settings = settings;
        _timeProvider = timeProvider;
    }

    /// <summary>What is installed now.</summary>
    public IpDataState State => Volatile.Read(ref _state);

    /// <summary>Replaces what is installed, in one reference write.</summary>
    public void Install(IpDataState state) => Volatile.Write(ref _state, state);

    /// <inheritdoc />
    public IpFacts Lookup(IPAddress address)
    {
        var state = State;
        if (state.Pair is not { } pair || !ServesConfiguredFolder(pair))
        {
            return IpFacts.Unknown;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var country = now - pair.CountryBuiltAt <= IpDataFiles.MaxAge ? CountryOf(pair.Country, address) : default;
        var network = now - pair.AsnBuiltAt <= IpDataFiles.MaxAge ? NetworkOf(pair.Asn, address) : default;
        return new IpFacts(country.Code, network.Number, country.Name, network.Name);
    }

    private bool ServesConfiguredFolder(IpDataPair pair)
    {
        try
        {
            var configured = _settings.CurrentValue.DataDirectory?.Trim();
            return !string.IsNullOrEmpty(configured) && SameFolder(pair.Directory, configured);
        }
        catch (InvalidOperationException)
        {
            // A settings value the binder cannot read: nothing is vouched for.
            return false;
        }
    }

    /// <summary>Whether two folder settings name the same folder, as Windows compares them.</summary>
    public static bool SameFolder(string a, string b) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(a.Trim()),
            Path.TrimEndingDirectorySeparator(b.Trim()),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The country's code, and its name in the reader's language (English, the reader's
    /// default): the name the data file carries, never translated here. A blank name is
    /// unknown.
    /// </summary>
    private static (string? Code, string? Name) CountryOf(DatabaseReader reader, IPAddress address)
    {
        try
        {
            return reader.TryCountry(address, out var response) && response?.Country is { } country
                ? (country.IsoCode, NameOrNull(country.Name))
                : default;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // An IPv6 address in a database without IPv6, a damaged record: nothing known.
            return default;
        }
    }

    /// <summary>The network's number, and the organisation the data file names for it.</summary>
    private static (long? Number, string? Name) NetworkOf(DatabaseReader reader, IPAddress address)
    {
        try
        {
            return reader.TryAsn(address, out var response) && response is not null
                ? (response.AutonomousSystemNumber, NameOrNull(response.AutonomousSystemOrganization))
                : default;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return default;
        }
    }

    /// <summary>The longest name an email shows; registered organisation names are far shorter.</summary>
    internal const int MaxNameLength = 100;

    /// <summary>
    /// A name as the unusual-sign-in email may show it. The names are third-party text (an
    /// autonomous system's organisation is whatever its registrant wrote): the email encodes
    /// them as HTML, and this also drops control and format characters (bidirectional
    /// overrides and isolates, zero-width characters), so a name cannot reorder or hide the
    /// text around it, and keeps at most <see cref="MaxNameLength"/> characters. Blank is
    /// unknown.
    /// </summary>
    internal static string? NameOrNull(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var kept = new System.Text.StringBuilder(Math.Min(name.Length, MaxNameLength));
        foreach (var c in name)
        {
            var category = char.GetUnicodeCategory(c);
            if (category is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format)
            {
                continue;
            }

            kept.Append(c);
        }

        var cleaned = kept.ToString().Trim();
        if (cleaned.Length > MaxNameLength)
        {
            cleaned = cleaned[..MaxNameLength].TrimEnd();
            if (char.IsHighSurrogate(cleaned[^1]))
            {
                cleaned = cleaned[..^1];
            }
        }

        return cleaned.Length == 0 ? null : cleaned;
    }
}
