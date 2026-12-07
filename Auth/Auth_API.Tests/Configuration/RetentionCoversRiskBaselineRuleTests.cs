using System.Text.Json;
using Auth.Application.Features.SystemSettings.Common;
using Auth.Application.SystemSettings;
using ErrorOr;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// S25 PR C (C9, the other side of ARR-0800): the console refuses an
/// <c>AccountDeletion:LoginAttemptRetentionDays</c> shorter than the sign-in comparison reads
/// (<c>Risk:BaselineDays</c>, as the comparison applies it within 30–365), with the existing
/// <c>SystemSettings.InvalidFieldValue</c> code: the sweep would delete rows the comparison's
/// window still counts. The baseline is the running value of the other section. A save that
/// does not name the field, and a reset to file values, are never refused.
/// </summary>
/// <remarks>Deliberate break: remove the rule from the <c>DataRetention</c> case; red.</remarks>
public class RetentionCoversRiskBaselineRuleTests
{
    private const string BaselineKey = "Risk:BaselineDays";

    private static List<Error> Save(string field, int value, string? baseline)
    {
        var errors = new List<Error>();
        var running = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { [BaselineKey] = baseline };
        SystemSettingsValueValidator.ValidateSectionRules(
            SystemSettingsRegistry.TryGet("DataRetention")!,
            [new KeyValuePair<string, JsonElement>(field, JsonDocument.Parse(value.ToString()).RootElement.Clone())],
            errors,
            key => running.TryGetValue(key, out var v) ? v : null);
        return errors;
    }

    [Theory]
    [InlineData(365, "90")]
    [InlineData(90, "90")]
    [InlineData(90, null)]
    [InlineData(30, "10")]
    public void Save_ARetentionThatCoversTheBaseline_IsAccepted(int retentionDays, string? baseline)
    {
        Save("LoginAttemptRetentionDays", retentionDays, baseline).Should().BeEmpty();
    }

    [Theory]
    [InlineData(89, "90", "90")]
    [InlineData(60, null, "90")]
    [InlineData(300, "9999", "365")]
    public void Save_ARetentionShorterThanTheBaseline_IsRefused(int retentionDays, string? baseline, string effective)
    {
        var error = Save("LoginAttemptRetentionDays", retentionDays, baseline).Should().ContainSingle().Subject;

        error.Code.Should().Be("SystemSettings.InvalidFieldValue");
        var args = (object[])error.Metadata!["args"];
        args[0].Should().Be("LoginAttemptRetentionDays");
        ((string)args[1]).Should().Contain($"{BaselineKey} ({effective})", "the baseline as the comparison applies it, within its bounds");
    }

    [Fact]
    public void Save_ThatDoesNotNameTheRetention_IsNotJudged()
    {
        Save("OutboxRetentionDays", 30, "365").Should().BeEmpty();
    }

    [Fact]
    public void Reset_OfTheSection_IsNeverRefused()
    {
        // The reset path validates with an empty payload: the file values come back, and the
        // comparison applies the smaller of the two windows at run time.
        var errors = new List<Error>();
        SystemSettingsValueValidator.ValidateSectionRules(
            SystemSettingsRegistry.TryGet("DataRetention")!,
            [],
            errors,
            key => key == "AccountDeletion:LoginAttemptRetentionDays" ? "30" : null,
            liveValue: key => key == BaselineKey ? "365" : null);

        errors.Should().BeEmpty();
    }
}
