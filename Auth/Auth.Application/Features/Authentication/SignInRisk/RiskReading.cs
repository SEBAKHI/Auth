namespace Auth.Application.Features.Authentication.SignInRisk;

/// <summary>What one rule says about its signal for one sign-in.</summary>
public enum RiskReading
{
    /// <summary>The signal could be judged and is not there.</summary>
    Absent = 0,

    /// <summary>The signal is there.</summary>
    Present = 1,

    /// <summary>The signal could not be judged: no data, an unusable address, a read that failed.</summary>
    Unknown = 2,
}
