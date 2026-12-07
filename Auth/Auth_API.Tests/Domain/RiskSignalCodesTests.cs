using System.Reflection;
using System.Text.RegularExpressions;
using Auth.Domain.Constants;
using Auth.Domain.Enums;

namespace Auth_API.Tests.Domain;

/// <summary>
/// S25 PR B (AD12): the sign-in risk event codes are an operator contract: the daily search of
/// the measurement and its gate count them. S16's coverage test is not merged, so this pins
/// them: exactly four, each in the signal-code format (LG5), at most 64 characters, unique.
/// The signal names are pinned too: a line writes them by name.
/// </summary>
/// <remarks>Deliberate break: rename one code; the pin turns red.</remarks>
public class RiskSignalCodesTests
{
    private static readonly Regex Format = new(@"^[A-Za-z][A-Za-z0-9-]*(\.[A-Za-z0-9][A-Za-z0-9-]*)+$");

    [Fact]
    public void Codes_ArePinned()
    {
        RiskSignalCodes.AnomalyDetected.Should().Be("risk.anomaly-detected");
        RiskSignalCodes.EvaluationFailed.Should().Be("risk.evaluation-failed");
        RiskSignalCodes.IpData.Should().Be("risk.ip-data");
        RiskSignalCodes.IpDataRefreshFailed.Should().Be("risk.ip-data-refresh-failed");
    }

    [Fact]
    public void All_ListsEveryConstant_EachWellFormedAndUnique()
    {
        var constants = typeof(RiskSignalCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        constants.Should().HaveCount(4);
        RiskSignalCodes.All.Should().BeEquivalentTo(constants);
        constants.Should().OnlyHaveUniqueItems();
        constants.Should().AllSatisfy(code =>
        {
            code.Length.Should().BeLessThanOrEqualTo(64);
            Format.IsMatch(code).Should().BeTrue($"{code} must follow the signal-code format");
        });
    }

    [Fact]
    public void Signals_ArePinnedByNameAndValue()
    {
        Enum.GetValues<RiskSignals>().ToDictionary(signal => signal.ToString(), signal => (int)signal)
            .Should().BeEquivalentTo(new Dictionary<string, int>
            {
                ["None"] = 0,
                ["NewDevice"] = 1,
                ["NewCountry"] = 2,
                ["NewNetwork"] = 4,
                ["AfterFailures"] = 8,
                ["Dormant"] = 16,
            });
    }
}
