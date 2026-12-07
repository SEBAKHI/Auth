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
/// <remarks>
/// Deliberate breaks: remove the rule from the <c>DataRetention</c> case (the refusal cases
/// go red); drop the rule's "the save names the field" guard (the two cases that must not be
/// judged go red).
/// </remarks>
public class RetentionCoversRiskBaselineRuleTests
{
    private const string BaselineKey = "Risk:BaselineDays";
    private const string RetentionKey = "AccountDeletion:LoginAttemptRetentionDays";

    private static List<Error> Save(string field, int value, string? baseline, string? runningRetention = null)
    {
        var errors = new List<Error>();
        var running = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [BaselineKey] = baseline,
            [RetentionKey] = runningRetention,
        };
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

    /// <summary>
    /// REVIEW 211 F1: the console sends every override of the section on each save. A
    /// retention already in force, below the baseline (legal before this rule), must not make
    /// every later save of the section fail; changing it to that value still does.
    /// Deliberate break: drop the "changed" condition; the first case goes red.
    /// </summary>
    [Theory]
    [InlineData("60", true)]
    [InlineData("365", false)]
    public void Save_OfTheWholeSection_JudgesTheRetentionOnlyWhenItChanges(string runningRetention, bool accepted)
    {
        var errors = new List<Error>();
        var running = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [BaselineKey] = "90",
            [RetentionKey] = runningRetention,
        };
        SystemSettingsValueValidator.ValidateSectionRules(
            SystemSettingsRegistry.TryGet("DataRetention")!,
            [
                new KeyValuePair<string, JsonElement>("LoginAttemptRetentionDays", JsonDocument.Parse("60").RootElement.Clone()),
                new KeyValuePair<string, JsonElement>("OutboxRetentionDays", JsonDocument.Parse("120").RootElement.Clone()),
            ],
            errors,
            key => running.TryGetValue(key, out var v) ? v : null);

        if (accepted)
        {
            errors.Should().BeEmpty("60 days is already in force; the administrator changed another field");
        }
        else
        {
            errors.Should().ContainSingle().Which.Code.Should().Be("SystemSettings.InvalidFieldValue");
        }
    }

    [Fact]
    public void Save_ThatDoesNotNameTheRetention_IsNotJudged()
    {
        // The running retention (30) is already below the baseline (365): only the guard on the
        // payload's fields keeps this save of another field from being refused for it.
        Save("OutboxRetentionDays", 30, "365", runningRetention: "30").Should().BeEmpty();
    }

    [Fact]
    public void Reset_OfTheSection_IsNeverRefused()
    {
        // The reset path validates with an empty payload: the file values come back, and the
        // comparison applies the smaller of the two windows at run time. Every lookup answers a
        // retention below the baseline, so only the guard on the payload keeps this green.
        var errors = new List<Error>();
        SystemSettingsValueValidator.ValidateSectionRules(
            SystemSettingsRegistry.TryGet("DataRetention")!,
            [],
            errors,
            key => key == RetentionKey ? "30" : null,
            liveValue: key => key switch { BaselineKey => "365", RetentionKey => "30", _ => null });

        errors.Should().BeEmpty();
    }
}
