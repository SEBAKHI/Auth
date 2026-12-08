using System.Net;
using System.Text;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// Builds a small MaxMind DB file in memory, for the IP data tests (S25, T-B5): no
/// downloaded database is ever committed, so every file a test loads is written here,
/// from the format's own description (search tree, data section, metadata).
/// </summary>
/// <remarks>
/// IPv4 only, 24-bit records, no pointers in the data section: enough for a country or a
/// network database of a few networks. The values a test reads come back through the real
/// reader, so a mistake here fails the tests rather than passing them.
/// </remarks>
internal sealed class MmdbTestDatabase
{
    private const int Empty = -1;
    private readonly List<(byte[] Network, int PrefixLength, Dictionary<string, object> Data)> _entries = [];
    private readonly Dictionary<string, object> _metadataOverrides = [];

    public MmdbTestDatabase(string databaseType, DateTime buildDateUtc)
    {
        DatabaseType = databaseType;
        BuildDateUtc = buildDateUtc;
    }

    public string DatabaseType { get; }

    public DateTime BuildDateUtc { get; }

    /// <summary>A country database (DB-IP's type name, which holds "Country").</summary>
    public static MmdbTestDatabase Country(DateTime builtAtUtc, string type = "DBIP-Country-Lite") => new(type, builtAtUtc);

    /// <summary>A network database (DB-IP's type name, compatible with "GeoLite2-ASN").</summary>
    public static MmdbTestDatabase Asn(DateTime builtAtUtc, string type = "DBIP-ASN-Lite (compat=GeoLite2-ASN)") => new(type, builtAtUtc);

    /// <summary>
    /// Maps <paramref name="cidr"/> (IPv4) to a country, named in English as
    /// <see cref="CountryNameOf"/> says: never the code itself, so a lookup that returned
    /// the code as the name would be seen.
    /// </summary>
    public MmdbTestDatabase WithCountry(string cidr, string isoCode) => With(cidr, new Dictionary<string, object>
    {
        ["country"] = new Dictionary<string, object>
        {
            ["iso_code"] = isoCode,
            ["names"] = new Dictionary<string, object> { ["en"] = CountryNameOf(isoCode) },
        },
    });

    /// <summary>Maps <paramref name="cidr"/> (IPv4) to a network named as <see cref="NetworkNameOf"/> says.</summary>
    public MmdbTestDatabase WithNetwork(string cidr, uint asn) => With(cidr, new Dictionary<string, object>
    {
        ["autonomous_system_number"] = asn,
        ["autonomous_system_organization"] = NetworkNameOf(asn),
    });

    /// <summary>The English name the test country databases carry for a code.</summary>
    public static string CountryNameOf(string isoCode) => $"Country of {isoCode}";

    /// <summary>The organisation the test network databases carry for a number.</summary>
    public static string NetworkNameOf(long asn) => $"Network {asn}";

    public MmdbTestDatabase With(string cidr, Dictionary<string, object> data)
    {
        var parts = cidr.Split('/');
        _entries.Add((IPAddress.Parse(parts[0]).GetAddressBytes(), int.Parse(parts[1]), data));
        return this;
    }

    /// <summary>Writes the database to <paramref name="path"/>.</summary>
    public string WriteTo(string path)
    {
        File.WriteAllBytes(path, Build());
        return path;
    }

    /// <summary>Replaces one metadata value, to build a file whose metadata is damaged.</summary>
    public MmdbTestDatabase WithMetadata(string key, object value)
    {
        _metadataOverrides[key] = value;
        return this;
    }

    public byte[] Build()
    {
        // The tree: each node holds two records (bit 0, bit 1); a record is a node, empty,
        // or one of the entries (data).
        var nodes = new List<int[]> { new[] { Empty, Empty } };
        var dataRecords = new Dictionary<(int Node, int Bit), int>();
        for (var entry = 0; entry < _entries.Count; entry++)
        {
            var (network, prefix, _) = _entries[entry];
            var node = 0;
            for (var depth = 0; depth < prefix; depth++)
            {
                var bit = (network[depth / 8] >> (7 - depth % 8)) & 1;
                if (depth == prefix - 1)
                {
                    dataRecords[(node, bit)] = entry;
                    break;
                }

                if (nodes[node][bit] == Empty)
                {
                    nodes.Add([Empty, Empty]);
                    nodes[node][bit] = nodes.Count - 1;
                }

                node = nodes[node][bit];
            }
        }

        var data = new List<byte>();
        var offsets = new int[_entries.Count];
        for (var entry = 0; entry < _entries.Count; entry++)
        {
            offsets[entry] = data.Count;
            Encode(data, _entries[entry].Data);
        }

        var nodeCount = nodes.Count;
        var file = new List<byte>();
        for (var node = 0; node < nodeCount; node++)
        {
            for (var bit = 0; bit < 2; bit++)
            {
                var value = dataRecords.TryGetValue((node, bit), out var entry)
                    ? nodeCount + 16 + offsets[entry]
                    : nodes[node][bit] == Empty ? nodeCount : nodes[node][bit];
                file.Add((byte)(value >> 16));
                file.Add((byte)(value >> 8));
                file.Add((byte)value);
            }
        }

        file.AddRange(new byte[16]);
        file.AddRange(data);
        file.AddRange([0xAB, 0xCD, 0xEF]);
        file.AddRange(Encoding.ASCII.GetBytes("MaxMind.com"));
        var metadata = new Dictionary<string, object>
        {
            ["binary_format_major_version"] = (ushort)2,
            ["binary_format_minor_version"] = (ushort)0,
            ["build_epoch"] = (ulong)new DateTimeOffset(DateTime.SpecifyKind(BuildDateUtc, DateTimeKind.Utc)).ToUnixTimeSeconds(),
            ["database_type"] = DatabaseType,
            ["description"] = new Dictionary<string, object> { ["en"] = "Test database" },
            ["ip_version"] = (ushort)4,
            ["languages"] = new object[] { "en" },
            ["node_count"] = (uint)nodeCount,
            ["record_size"] = (ushort)24,
        };
        foreach (var (key, value) in _metadataOverrides)
        {
            metadata[key] = value;
        }

        Encode(file, metadata);

        return file.ToArray();
    }

    private static void Encode(List<byte> output, object value)
    {
        switch (value)
        {
            case string text:
                var bytes = Encoding.UTF8.GetBytes(text);
                Control(output, 2, bytes.Length);
                output.AddRange(bytes);
                break;
            case Dictionary<string, object> map:
                Control(output, 7, map.Count);
                foreach (var (key, item) in map)
                {
                    Encode(output, key);
                    Encode(output, item);
                }

                break;
            case object[] array:
                Control(output, 11, array.Length);
                foreach (var item in array)
                {
                    Encode(output, item);
                }

                break;
            case ushort number:
                Unsigned(output, 5, number);
                break;
            case uint number:
                Unsigned(output, 6, number);
                break;
            case ulong number:
                Unsigned(output, 9, number);
                break;
            default:
                throw new NotSupportedException(value.GetType().Name);
        }
    }

    private static void Unsigned(List<byte> output, int type, ulong number)
    {
        var bytes = new List<byte>();
        for (var n = number; n > 0; n >>= 8)
        {
            bytes.Insert(0, (byte)n);
        }

        Control(output, type, bytes.Count);
        output.AddRange(bytes);
    }

    // The control byte: the type in its top three bits (0 and an extra byte for an extended
    // type), the size in its low five, and the size's extra bytes after.
    private static void Control(List<byte> output, int type, int size)
    {
        var (sizeBits, extra) = size switch
        {
            < 29 => (size, Array.Empty<byte>()),
            < 285 => (29, new[] { (byte)(size - 29) }),
            < 65821 => (30, new[] { (byte)((size - 285) >> 8), (byte)(size - 285) }),
            _ => (31, new[] { (byte)((size - 65821) >> 16), (byte)((size - 65821) >> 8), (byte)(size - 65821) }),
        };

        if (type <= 7)
        {
            output.Add((byte)((type << 5) | sizeBits));
        }
        else
        {
            output.Add((byte)sizeBits);
            output.Add((byte)(type - 7));
        }

        output.AddRange(extra);
    }
}
