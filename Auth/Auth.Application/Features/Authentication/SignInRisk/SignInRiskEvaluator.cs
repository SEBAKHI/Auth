using Auth.Application.Interfaces;
using Auth.Domain.Enums;

namespace Auth.Application.Features.Authentication.SignInRisk;

/// <summary>
/// Compares one platform sign-in with the account's history (S25, AD5): runs every
/// registered rule on what was read and collects the signals present and unknown.
/// </summary>
public interface ISignInRiskEvaluator
{
    /// <summary>
    /// Judges the five signals from what was read. Pure: reads nothing, waits on nothing,
    /// writes nothing; the IP data it consults is already in memory.
    /// </summary>
    RiskAssessment Evaluate(SignInRiskInput input);
}

/// <inheritdoc cref="ISignInRiskEvaluator" />
public sealed class SignInRiskEvaluator : ISignInRiskEvaluator
{
    private readonly IReadOnlyList<IRiskSignalRule> _rules;
    private readonly IIpIntelligence _ipIntelligence;

    public SignInRiskEvaluator(IEnumerable<IRiskSignalRule> rules, IIpIntelligence ipIntelligence)
    {
        _rules = rules.ToList();
        _ipIntelligence = ipIntelligence;
    }

    /// <inheritdoc />
    public RiskAssessment Evaluate(SignInRiskInput input)
    {
        var context = SignInRiskContext.Build(input, _ipIntelligence);

        var present = RiskSignals.None;
        var unknown = RiskSignals.None;
        foreach (var rule in _rules)
        {
            switch (rule.Read(context))
            {
                case RiskReading.Present:
                    present |= rule.Signal;
                    break;
                case RiskReading.Unknown:
                    unknown |= rule.Signal;
                    break;
            }
        }

        return new RiskAssessment(present, unknown);
    }
}
