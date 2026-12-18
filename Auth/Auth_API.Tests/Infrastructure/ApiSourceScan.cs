namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// Reads the solution's own source text, for the guards that can only be
/// written over it.
/// </summary>
/// <remarks>
/// Several guards in this suite compare a catalogue against what the code
/// actually does, and reflection cannot see the difference: a string passed as
/// an argument, or demanded inside a method body, leaves no metadata behind.
/// Those guards read the source. This is the one place that walks to the
/// solution root and enumerates it, so a guard cannot quietly scan a different
/// tree than its neighbour.
/// </remarks>
internal static class ApiSourceScan
{
    /// <summary>Every C# file of the solution's production projects: test projects and build output left out.</summary>
    internal static IEnumerable<(string File, string Source)> ProductionSources()
    {
        var root = SolutionDirectory();
        var testProjects = TestProjectDirectories();

        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (!IsProductionPath(Path.GetRelativePath(root, file), testProjects))
            {
                continue;
            }

            yield return (file, File.ReadAllText(file));
        }
    }

    /// <summary>
    /// The directory of every test project, from the solution directory: each holds a project file that
    /// references the test SDK.
    /// </summary>
    internal static IReadOnlyList<string> TestProjectDirectories()
    {
        var root = SolutionDirectory();
        return Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
            .Where(project => File.ReadAllText(project).Contains("Microsoft.NET.Test.Sdk", StringComparison.Ordinal))
            .Select(project => Path.GetRelativePath(root, Path.GetDirectoryName(project)!).Replace('\\', '/'))
            .ToList();
    }

    /// <summary>
    /// Whether a file, by its path from the solution directory, is production source: outside build output
    /// and outside every test project. A test project is left out by its directory, never by a word in a
    /// path, so a production file whose path holds "Tests" is read like any other (review of #232).
    /// </summary>
    internal static bool IsProductionPath(string relativePath, IReadOnlyCollection<string> testProjectDirectories)
    {
        var path = relativePath.Replace('\\', '/');
        return !path.Split('/').Any(segment => segment is "bin" or "obj")
            && !testProjectDirectories.Any(project => path.StartsWith(project + "/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Every database script of the <c>Auth_DB</c> project, build output excluded.</summary>
    /// <remarks>
    /// Building or publishing the database project writes whole-schema scripts under
    /// <c>bin</c> (a <c>.publish.sql</c> per publish) that repeat every name in the model.
    /// A guard that counted those would pass on a fresh clone and fail on any machine that
    /// had ever published, so the walk leaves build output out here, once, for all of them.
    /// </remarks>
    internal static IEnumerable<string> DatabaseScripts() =>
        Directory.EnumerateFiles(Path.Combine(SolutionDirectory(), "Auth_DB"), "*.sql", SearchOption.AllDirectories)
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"));

    /// <summary>The directory holding <c>Auth.sln</c>.</summary>
    internal static string SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Auth.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Auth.sln not found above the test output directory.");
    }
}
