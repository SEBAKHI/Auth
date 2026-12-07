using System.Net;

namespace Auth.Application.Interfaces;

/// <summary>
/// What the local IP data says about one public address (S25, AD4): its country and its
/// network (autonomous system). Either may be unknown on its own.
/// </summary>
/// <param name="CountryCode">The ISO 3166-1 country code; null when unknown.</param>
/// <param name="AutonomousSystemNumber">The network's autonomous system number; null when unknown.</param>
public readonly record struct IpFacts(string? CountryCode, long? AutonomousSystemNumber)
{
    /// <summary>Nothing is known.</summary>
    public static IpFacts Unknown => default;
}

/// <summary>
/// Looks addresses up in the IP data already loaded in memory (S25, AD4). Never reads a
/// file, never waits for one to load, never calls out: a lookup while no data is loaded,
/// or with data older than its limit, answers <see cref="IpFacts.Unknown"/>.
/// </summary>
public interface IIpIntelligence
{
    /// <summary>The facts known about <paramref name="address"/>; never throws.</summary>
    IpFacts Lookup(IPAddress address);
}
