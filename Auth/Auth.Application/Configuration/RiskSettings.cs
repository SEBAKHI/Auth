namespace Auth.Application.Configuration;

/// <summary>
/// The comparison of each platform sign-in with the account's history (S25, R-SET8). Read
/// per sign-in through <c>IOptionsMonitor</c>, so every value is hot.
/// </summary>
/// <remarks>
/// There is no mode yet: this release only measures (a log line per unusual sign-in), and
/// notifies nobody. The notice, and the setting that switches it on, come with the next.
/// </remarks>
public class RiskSettings
{
    public const string SectionName = "Risk";

    /// <summary>The smallest window either day count may hold.</summary>
    public const int MinDays = 30;

    /// <summary>The largest window either day count may hold.</summary>
    public const int MaxDays = 365;

    /// <summary>
    /// The folder the two IP data files (country and network) live in, downloaded there once
    /// a month: an absolute path to a folder the server can write and the web server does not
    /// serve. Empty (the default) loads no data, so the country and network signals are
    /// unknown and the security posture says so in Production. Read-only in the console: a
    /// path anyone with the settings permission could change would let them make the server
    /// write files wherever its process can.
    /// </summary>
    public string DataDirectory { get; set; } = string.Empty;

    /// <summary>
    /// How many days of the account's successful sign-ins are its usual places, 30 to 365.
    /// Never longer than the sign-in history is kept: the effective value is the smaller of
    /// the two.
    /// </summary>
    public int BaselineDays { get; set; } = 90;

    /// <summary>
    /// How many days without a sign-in or a session's activity make an account dormant,
    /// 30 to 365. Measured against the smaller of this and the effective baseline window.
    /// </summary>
    public int DormancyDays { get; set; } = 90;

    /// <summary>
    /// The baseline window in force: <see cref="BaselineDays"/> within 30–365, and never
    /// longer than the sign-in history's retention, read at every evaluation.
    /// </summary>
    public int EffectiveBaselineDays(int loginAttemptRetentionDays) =>
        Math.Min(Math.Clamp(BaselineDays, MinDays, MaxDays), loginAttemptRetentionDays);

    /// <summary>
    /// The dormancy window in force: the smaller of <see cref="DormancyDays"/> (within
    /// 30–365) and the effective baseline window.
    /// </summary>
    public int EffectiveDormancyDays(int loginAttemptRetentionDays) =>
        Math.Min(Math.Clamp(DormancyDays, MinDays, MaxDays), EffectiveBaselineDays(loginAttemptRetentionDays));
}
