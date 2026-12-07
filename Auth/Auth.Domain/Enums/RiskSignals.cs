namespace Auth.Domain.Enums;

/// <summary>
/// The five things a platform sign-in is compared on once it has succeeded (S25, AD5).
/// A flag says the signal is present; whether a signal could be judged at all is carried
/// beside it, in a second value of the same type, so "absent" and "unknown" never mix.
/// </summary>
/// <remarks>
/// The values are part of the log contract: a line writes them by name. A value is never
/// renamed or reused.
/// </remarks>
[Flags]
public enum RiskSignals
{
    /// <summary>No signal.</summary>
    None = 0,

    /// <summary>The browser was not one the account had signed in from before.</summary>
    NewDevice = 1,

    /// <summary>The address's country was not among those of the account's recent sign-ins.</summary>
    NewCountry = 2,

    /// <summary>The address's network (its autonomous system) was not among those of the recent sign-ins.</summary>
    NewNetwork = 4,

    /// <summary>At least three refused passwords came for the account since its last success, within the hour.</summary>
    AfterFailures = 8,

    /// <summary>The account had been inactive longer than the dormancy window.</summary>
    Dormant = 16,
}
