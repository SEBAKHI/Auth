using System.Globalization;
using Auth.Infrastructure.BotDefense;
using Auth_API.Common.Logging;
using Microsoft.Extensions.Configuration;
using Serilog;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// OI-339: a log file that reaches its size goes on in a new file, and the oldest files leave. Each of the three
/// logs is opened as it ships, with only its folder and a size of one byte replaced, so that its second line is
/// already past the size.
/// </summary>
/// <remarks>Deliberate break, verified red: <c>rollOnFileSizeLimit</c> taken out of one of the three.</remarks>
public sealed class LogFileSizeTests : IDisposable
{
    private const long MostBytesOfOneServer = 10_000_000_000;

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("log-file-size-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [InlineData("Auth_API")]
    [InlineData("API_Gateway")]
    public void TheShippedLog_PastItsSize_GoesOnInANewFile(string project)
    {
        var file = ShippedFileSink(project).Path;
        var settings = new ConfigurationBuilder()
            .AddJsonFile(SettingsPath(project))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{file}:Args:path"] = Path.Combine(_folder.FullName, "log-.log"),
                [$"{file}:Args:fileSizeLimitBytes"] = "1",
            })
            .Build();

        WriteTwoLines(new LoggerConfiguration().ReadFrom.Configuration(settings));

        TheLastLine_StandsInASecondFile();
    }

    [Fact]
    public void TheVerdictLog_PastItsSize_GoesOnInANewFile()
    {
        WriteTwoLines(new LoggerConfiguration().WriteBotVerdictFile(sink =>
            BotVerdictLogFile.ToFile(sink, Path.Combine(_folder.FullName, "log-.log"), fileSizeLimitBytes: 1)));

        TheLastLine_StandsInASecondFile();
    }

    [Fact]
    public void TheThreeLogsOfOneServer_StayUnderTenGigabytes()
    {
        var most = ShippedBytes("Auth_API")
            + ShippedBytes("API_Gateway")
            + (BotVerdictLogFile.FileSizeLimitBytes * BotVerdictLogFile.RetainedFiles);

        most.Should().BeLessThanOrEqualTo(MostBytesOfOneServer);
    }

    /// <summary>From the recorder's source, the one the verdict log takes; the other two take every source.</summary>
    private static void WriteTwoLines(LoggerConfiguration configuration)
    {
        using var logger = configuration.CreateLogger();
        logger.ForContext<BotDefenseVerdictRecorder>().Information("the first line");
        logger.ForContext<BotDefenseVerdictRecorder>().Information("the last line");
    }

    private void TheLastLine_StandsInASecondFile()
    {
        var files = _folder.GetFiles().OrderBy(file => file.Name, StringComparer.Ordinal).ToList();

        files.Should().HaveCount(2, "the line past the size is written, in a file of its own");
        files[1].Name.Should().EndWith("_001.log");
        File.ReadAllText(files[1].FullName).Should().Contain("the last line");
    }

    private static long ShippedBytes(string project)
    {
        var file = ShippedFileSink(project);
        return Number(file, "fileSizeLimitBytes") * Number(file, "retainedFileCountLimit");
    }

    private static long Number(IConfigurationSection file, string key)
    {
        var value = file[$"Args:{key}"];
        value.Should().NotBeNull("{0} is a number the shipped file names", key);
        return long.Parse(value!, CultureInfo.InvariantCulture);
    }

    private static IConfigurationSection ShippedFileSink(string project) =>
        new ConfigurationBuilder().AddJsonFile(SettingsPath(project)).Build()
            .GetSection("Serilog:WriteTo").GetChildren()
            .Single(sink => sink["Name"] == "File");

    private static string SettingsPath(string project) =>
        Path.Combine(ApiSourceScan.SolutionDirectory(), project, "appsettings.json");
}
