using Auth.Domain.Enums;

namespace Auth.Application.Features.Authentication.SignInRisk;

/// <summary>
/// One of the five signals a platform sign-in is compared on (S25, AD5). Every registered
/// rule runs for every sign-in: they are the parts of one comparison, not alternatives.
/// </summary>
public interface IRiskSignalRule
{
    /// <summary>The single signal this rule judges.</summary>
    RiskSignals Signal { get; }

    /// <summary>Judges the signal; never throws for missing data, which is <see cref="RiskReading.Unknown"/>.</summary>
    RiskReading Read(SignInRiskContext context);
}
