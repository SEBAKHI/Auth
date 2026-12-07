using Auth.Domain.Enums;

namespace Auth.Application.Features.Authentication.SignInRisk;

/// <summary>
/// The outcome of one sign-in's comparison: which signals are present, and which could not
/// be judged. A signal in neither is absent.
/// </summary>
/// <param name="Present">The signals found.</param>
/// <param name="Unknown">The signals that could not be judged.</param>
public sealed record RiskAssessment(RiskSignals Present, RiskSignals Unknown)
{
    /// <summary>
    /// Whether the sign-in is unusual under the notice rule (5-1): a new country, refused
    /// passwords before it, a dormant account, or a new device on a new network together.
    /// A new network alone, or a new device alone, is not: both are common for honest people
    /// (a phone, a café, a cleared browser). Unknown never counts.
    /// </summary>
    public bool IsAnomalous =>
        (Present & (RiskSignals.NewCountry | RiskSignals.AfterFailures | RiskSignals.Dormant)) != 0
        || (Present & (RiskSignals.NewDevice | RiskSignals.NewNetwork)) == (RiskSignals.NewDevice | RiskSignals.NewNetwork);
}
