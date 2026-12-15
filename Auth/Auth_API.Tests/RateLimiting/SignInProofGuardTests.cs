namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// Deviation 470 (b), source-level: every success marker in the application layer names what its
/// secret proved, through one of <c>SignInProof</c>'s factories, and none passes nothing (null,
/// default, an empty id). The compiler keeps a null out of the parameter's type, and the request's
/// context refuses one at run time; this keeps a literal "nothing" from reaching either.
/// </summary>
public sealed class SignInProofGuardTests
{
    [Fact]
    public void EveryMark_NamesWhatItsSecretProved_NeverNothing()
    {
        var marks = ApplicationSources()
            .SelectMany(file => Marks(File.ReadAllText(file)).Select(argument => (File: Path.GetFileName(file), Argument: argument)))
            .ToList();

        marks.Should().HaveCountGreaterThanOrEqualTo(21, "the scan must find the handlers' marks, or it proves nothing");
        marks.Should().AllSatisfy(mark =>
        {
            mark.Argument.Should().MatchRegex(@"SignInProof\.(Account|Invitation|EmailCode|ProviderIdentity)\(",
                $"{mark.File} names what its secret proved");
            mark.Argument.Should().NotMatchRegex(@"\b(null|default)\b|Guid\.Empty",
                $"{mark.File} never marks a success that names nothing");
        });
    }

    /// <summary>The argument of each <c>.SecretAccepted(</c> call in <paramref name="source"/>, up to its closing parenthesis.</summary>
    private static IEnumerable<string> Marks(string source)
    {
        const string call = ".SecretAccepted(";
        for (var at = source.IndexOf(call, StringComparison.Ordinal); at >= 0; at = source.IndexOf(call, at + 1, StringComparison.Ordinal))
        {
            var start = at + call.Length;
            var end = start;
            for (var depth = 1; depth > 0; end++)
            {
                depth += source[end] switch { '(' => 1, ')' => -1, _ => 0 };
            }

            yield return source[start..(end - 1)];
        }
    }

    /// <summary>The application layer's own source files, generated ones left out.</summary>
    private static IEnumerable<string> ApplicationSources()
    {
        var separator = Path.DirectorySeparatorChar;
        return Directory.GetFiles(Path.Combine(SolutionDirectory(), "Auth.Application"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                && !file.Contains($"{separator}bin{separator}", StringComparison.Ordinal));
    }

    private static string SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Auth.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Auth.sln not found above the test output directory.");
    }
}
