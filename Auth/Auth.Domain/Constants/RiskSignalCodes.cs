namespace Auth.Domain.Constants;

/// <summary>
/// The event codes of the sign-in risk log lines (S25, AD12), written as <c>{EventCode}</c>
/// in the message template so a search matches the code and never the wording.
/// </summary>
/// <remarks>
/// <para>
/// The values are part of the operator's contract: the daily search of the measurement and
/// its gate count them. A value is never renamed or reused. <c>RiskSignalCodesTests</c> pins
/// each one and the format every signal code follows.
/// </para>
/// <para>
/// A line carries the account id, the signals and the elapsed time. It never carries the
/// country, the network, the client address, the email address or the user agent (AD11).
/// </para>
/// </remarks>
public static class RiskSignalCodes
{
    /// <summary>A platform sign-in was unusual under the notice rule. Warning.</summary>
    public const string AnomalyDetected = "risk.anomaly-detected";

    /// <summary>
    /// A sign-in's history could not be read within the time allowed, or the account's own
    /// rows were too many to search: the signals read from the database are unknown. Warning.
    /// </summary>
    public const string EvaluationFailed = "risk.evaluation-failed";

    /// <summary>The state of the two IP data files, written by the security posture.</summary>
    public const string IpData = "risk.ip-data";

    /// <summary>The monthly download of the IP data failed; the loaded pair stays. Warning, at most once a day.</summary>
    public const string IpDataRefreshFailed = "risk.ip-data-refresh-failed";

    /// <summary>Every code above, for the format and uniqueness checks.</summary>
    public static IReadOnlyList<string> All { get; } =
        [AnomalyDetected, EvaluationFailed, IpData, IpDataRefreshFailed];
}
