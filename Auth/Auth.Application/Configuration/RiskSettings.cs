namespace Auth.Application.Configuration;

/// <summary>
/// The comparison of each platform sign-in with the account's history (S25, R-SET8). Read
/// per sign-in through <c>IOptionsMonitor</c>, so every value is hot.
/// </summary>
/// <remarks>
/// <see cref="Mode"/> decides what an unusual sign-in does: a log line only
/// (<see cref="RiskMode.Monitor"/>, the default), or also an email to its owner in place of
/// that sign-in's new-device email (<see cref="RiskMode.Notify"/>). Nothing is ever refused.
/// </remarks>
public class RiskSettings
{
    public const string SectionName = "Risk";

    /// <summary>
    /// What an unusual platform sign-in does (S25, AD7): <c>Monitor</c>, the default, writes
    /// the <c>risk.anomaly-detected</c> line and leaves every email exactly as it was;
    /// <c>Notify</c> also emails the account's owner an unusual-sign-in notice in place of
    /// that sign-in's new-device notice, at most once per person per hour. Switch to
    /// <c>Notify</c> only after the measurement window's gate (ADR 0008). Hot: read once per
    /// sign-in. Bound as text and read through <see cref="ModeInForce"/>, which never throws.
    /// Temporary: it is removed once <c>Notify</c> has held (SUNSET(S25)).
    /// </summary>
    public string Mode { get; set; } = nameof(RiskMode.Monitor);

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

    /// <summary>
    /// The <see cref="Mode"/> in force. Exactly one name, matched ignoring case and
    /// surrounding spaces; anything else (a typo, a number, a list such as
    /// <c>"Monitor,Notify"</c>, which an enum parse would read as flags) reads as
    /// <see cref="RiskMode.Monitor"/>: a slip in a settings file must not start emailing every
    /// account. The console offers only the valid names.
    /// </summary>
    public RiskMode ModeInForce => NamedMode ?? RiskMode.Monitor;

    /// <summary>
    /// Whether <see cref="Mode"/> holds something that is not one of its names (blank is the
    /// default, not a mistake): <see cref="ModeInForce"/> then reads <see cref="RiskMode.Monitor"/>,
    /// and the comparison says so in its log, so a slip in a settings file is not silent.
    /// </summary>
    public bool ModeIsUnrecognised => !string.IsNullOrWhiteSpace(Mode) && NamedMode is null;

    /// <summary>
    /// Whether a folder for the IP data is set (<see cref="DataDirectory"/> not blank): the only
    /// state in which addresses are looked up in DB-IP's data, so the only one in which the
    /// sign-in pages carry its attribution (the public branding's <c>IpDataAttributionShown</c>).
    /// </summary>
    public bool IpDataFolderConfigured => !string.IsNullOrWhiteSpace(DataDirectory);

    /// <summary>The mode <see cref="Mode"/> names exactly, ignoring case and surrounding spaces; null otherwise.</summary>
    private RiskMode? NamedMode
    {
        get
        {
            var name = Mode?.Trim();
            foreach (var mode in Enum.GetValues<RiskMode>())
            {
                if (string.Equals(name, mode.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    return mode;
                }
            }

            return null;
        }
    }
}

/// <summary>
/// What an unusual platform sign-in does: the values of <see cref="RiskSettings.Mode"/>.
/// Neither refuses anything.
/// </summary>
public enum RiskMode
{
    /// <summary>Write <c>risk.anomaly-detected</c> and nothing else; every email as before.</summary>
    Monitor = 0,

    /// <summary>
    /// Also email the owner an unusual-sign-in notice in place of the sign-in's new-device
    /// notice, at most once per person per hour, and write the <c>user.sign-in-unusual</c>
    /// audit row.
    /// </summary>
    Notify = 1
}
