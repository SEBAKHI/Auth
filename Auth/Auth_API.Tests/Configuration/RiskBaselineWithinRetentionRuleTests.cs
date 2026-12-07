using System.Text.Json;
using Auth.Application.Features.SystemSettings.Common;
using Auth.Application.SystemSettings;
using ErrorOr;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// S25 PR B (ARR-0800): the console refuses a <c>Risk:BaselineDays</c> longer than the sign-in
/// history is kept (<c>AccountDeletion:LoginAttemptRetentionDays</c>, as the sweep reads it),
/// with the existing <c>SystemSettings.InvalidFieldValue</c> code: the comparison would read a
/// window whose rows are already deleted. The retention is the running value of the other
/// section. A save that does not name the field is not judged.
/// </summary>
/// <remarks>Deliberate break: remove the <c>Risk</c> case from the validator; red.</remarks>
public class RiskBaselineWithinRetentionRuleTests
{
    private const string RetentionKey = "AccountDeletion:LoginAttemptRetentionDays";

    private static List<Error> Save(string field, int value, string? retention)
    {
        var errors = new List<Error>();
        var running = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { [RetentionKey] = retention };
        SystemSettingsValueValidator.ValidateSectionRules(
            SystemSettingsRegistry.TryGet("Risk")!,
            [new KeyValuePair<string, JsonElement>(field, JsonDocument.Parse(value.ToString()).RootElement.Clone())],
            errors,
            key => running.TryGetValue(key, out var v) ? v : null);
        return errors;
    }

    [Theory]
    [InlineData(90, "90")]
    [InlineData(365, null)]
    [InlineData(200, "9999")]
    public void Save_ABaselineWithinTheRetention_IsAccepted(int baselineDays, string? retention)
    {
        Save("BaselineDays", baselineDays, retention).Should().BeEmpty();
    }

    [Theory]
    [InlineData(91, "90", "90")]
    [InlineData(60, "10", "30")]
    public void Save_ABaselineLongerThanTheRetention_IsRefused(int baselineDays, string retention, string effective)
    {
        var error = Save("BaselineDays", baselineDays, retention).Should().ContainSingle().Subject;

        error.Code.Should().Be("SystemSettings.InvalidFieldValue");
        var args = (object[])error.Metadata!["args"];
        args[0].Should().Be("BaselineDays");
        ((string)args[1]).Should().Contain($"{RetentionKey} ({effective})", "the retention as the sweep applies it, within its bounds");
    }

    [Fact]
    public void Save_ThatDoesNotNameTheBaseline_IsNotJudged()
    {
        Save("DormancyDays", 365, "30").Should().BeEmpty();
    }
}
