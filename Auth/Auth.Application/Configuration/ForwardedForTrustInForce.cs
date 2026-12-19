namespace Auth.Application.Configuration;

/// <summary>
/// The forwarded-for trust this process runs with (OI-332): read once at startup, as the client address resolver
/// reads it. <see cref="GatewaySettings.ForwardedForTrust"/> follows a reload of the settings file, which the
/// running resolver never sees, so whatever reports the trust reads it here.
/// </summary>
/// <param name="Trust">The trust read at startup.</param>
public sealed record ForwardedForTrustInForce(ForwardedForTrust Trust);
