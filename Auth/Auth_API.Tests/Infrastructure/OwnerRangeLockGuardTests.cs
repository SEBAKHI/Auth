using System.Text.RegularExpressions;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// OI-341, R12: a count or a sum that decides a limit inside the statement that writes holds a range lock on its
/// owner's rows, and it must reach them by the owner's index. A small table is otherwise read whole, so the lock
/// takes every owner's rows: two people who do the same thing at the same moment wait for each other, and the
/// database fails one of them.
/// </summary>
/// <remarks>
/// Text only: a hint that no index can serve fails when the statement runs (error 8622), so a new one is run once
/// against a real database. Deliberate breaks, verified red: FORCESEEK taken out of one statement; a count under a
/// range lock without it added to another repository.
/// </remarks>
public sealed class OwnerRangeLockGuardTests
{
    private static readonly Regex CountUnderRangeLock = new(
        @"\b(?:COUNT|COUNT_BIG|SUM)\s*\((?:(?!\bSELECT\b|\bFROM\b).)*\bFROM\s+\[dbo\]\.\[(?<table>\w+)\](?:\s+(?:AS\s+)?\w+)?\s+WITH\s*\((?<hints>[^)]*\b(?:HOLDLOCK|SERIALIZABLE)\b[^)]*)\)",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>
    /// The one count read without the owner's index. No index on <c>Organizations</c> serves it, and it is the first
    /// statement of its transaction, so whoever waits for it holds nothing another one waits for.
    /// </summary>
    private const string Exempt = "OrganizationRepository.cs: Organizations";

    [Fact]
    public void EveryCountUnderARangeLock_ReachesItsOwnersRowsByTheIndex()
    {
        var counts = ApiSourceScan.ProductionSources()
            .Where(source => source.File.Contains("Auth.Infrastructure", StringComparison.Ordinal))
            .SelectMany(source => CountUnderRangeLock.Matches(source.Source).Select(match => (
                Where: $"{Path.GetFileName(source.File)}: {match.Groups["table"].Value}",
                Hints: match.Groups["hints"].Value)))
            .ToList();

        counts.Where(count => count.Hints.Contains("FORCESEEK", StringComparison.Ordinal)).Select(count => count.Where)
            .Distinct().Should().BeEquivalentTo(
            [
                "ApplicationMachineKeyRepository.cs: ApplicationMachineKeys",
                "TwoFactorChallengeRepository.cs: TwoFactorChallenges",
                "UserListViewRepository.cs: UserListViews",
                "UserPasskeyRepository.cs: UserPasskeys",
            ], "these are the counts the guard is known to see");
        counts.Where(count => !count.Hints.Contains("FORCESEEK", StringComparison.Ordinal)).Select(count => count.Where)
            .Should().Equal([Exempt], "a count under a range lock names FORCESEEK, or its reason stands here");
    }
}
