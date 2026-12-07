using Auth.Infrastructure.IpIntelligence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Authentication.SignInRisk;

/// <summary>
/// A temporary folder holding generated IP data files under their published names, deleted
/// with the test. Never a downloaded database (T-B5).
/// </summary>
internal sealed class IpDataTestFolder : IDisposable
{
    public IpDataTestFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "s25-ipdata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    /// <summary>A country file and a network file for <paramref name="month"/> that map 198.51.100.0/24.</summary>
    public void WritePair(DateOnly month, DateTime builtAtUtc, string country = "DE", uint asn = 64500)
    {
        Write(IpDataKind.Country, month, MmdbTestDatabase.Country(builtAtUtc).WithCountry("198.51.100.0/24", country));
        Write(IpDataKind.Asn, month, MmdbTestDatabase.Asn(builtAtUtc).WithNetwork("198.51.100.0/24", asn));
    }

    public string Write(IpDataKind kind, DateOnly month, MmdbTestDatabase database) =>
        database.WriteTo(FileOf(kind, month));

    public string FileOf(IpDataKind kind, DateOnly month) => System.IO.Path.Combine(Path, IpDataFiles.FileName(kind, month));

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // A test that failed mid-way may hold nothing open; a left-over temp folder is harmless.
        }
    }
}
