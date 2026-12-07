using Auth.Application.Interfaces;
using Auth.Domain.Events;
using Auth.Domain.ReadModels.Authentication;

namespace Auth.Application.Features.Authentication.SignInRisk;

/// <summary>
/// One sign-in's comparison, ready for the rules: what was read, and the places derived
/// from it in memory (country and network of this sign-in and of the account's usual
/// addresses). Built once per sign-in, so the address lookups happen once for all rules.
/// </summary>
/// <remarks>
/// The countries and networks exist only here, for the length of one comparison: they are
/// never stored, logged or audited (AD11).
/// </remarks>
public sealed class SignInRiskContext
{
    private SignInRiskContext(
        SignInRiskInput input,
        IpFacts? current,
        IReadOnlySet<string> knownCountries,
        IReadOnlySet<long> knownNetworks)
    {
        Input = input;
        Current = current;
        KnownCountries = knownCountries;
        KnownNetworks = knownNetworks;
    }

    /// <summary>What was read.</summary>
    public SignInRiskInput Input { get; }

    /// <summary>The sign-in.</summary>
    public SignInSucceededEvent SignIn => Input.SignIn;

    /// <summary>The attempt rows, when they were read.</summary>
    public SignInAttemptEvidence? Attempts => Input.Attempts;

    /// <summary>
    /// Whether the account's usual addresses were read: the attempt rows were read and were
    /// not too many to search.
    /// </summary>
    public bool BaselineRead => Input.Attempts is { Flooded: false };

    /// <summary>Whether the account has platform sign-ins in the baseline window before this one.</summary>
    public bool HasEarlierSignIns => BaselineRead && Input.Attempts!.BaselineAddresses.Count > 0;

    /// <summary>
    /// What the IP data says about this sign-in's address; null when the address may not be
    /// compared (not stated by the gateway, not public, not parseable).
    /// </summary>
    public IpFacts? Current { get; }

    /// <summary>The countries of the account's usual public addresses that the IP data knows.</summary>
    public IReadOnlySet<string> KnownCountries { get; }

    /// <summary>The networks of the account's usual public addresses that the IP data knows.</summary>
    public IReadOnlySet<long> KnownNetworks { get; }

    /// <summary>Derives the places of one sign-in and of its baseline from the IP data in memory.</summary>
    public static SignInRiskContext Build(SignInRiskInput input, IIpIntelligence ipIntelligence)
    {
        var comparable = ClientNetworkClassifier.ComparableAddress(input.SignIn.IpAddress, input.SignIn.Provenance);
        IpFacts? current = comparable is null ? null : ipIntelligence.Lookup(comparable);

        var countries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var networks = new HashSet<long>();

        // Only worth doing when there is something to compare this sign-in's place with.
        if (current is not null && input.Attempts is { Flooded: false } attempts)
        {
            foreach (var stored in attempts.BaselineAddresses)
            {
                if (ClientNetworkClassifier.PublicAddress(stored) is not { } address)
                {
                    continue;
                }

                var facts = ipIntelligence.Lookup(address);
                if (facts.CountryCode is { Length: > 0 } country)
                {
                    countries.Add(country);
                }

                if (facts.AutonomousSystemNumber is { } network)
                {
                    networks.Add(network);
                }
            }
        }

        return new SignInRiskContext(input, current, countries, networks);
    }
}
