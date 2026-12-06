using Auth.Domain.Entities;
using Auth.Domain.ValueObjects;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// People's agreements that an actor application may act for them (OI-293 P5), one per person,
/// application and program address.
/// </summary>
public interface IDelegationConsentRepository
{
    /// <summary>Stores <paramref name="consent"/> unless the same agreement is already there.</summary>
    /// <returns>True when a row was written now; false when it was already given.</returns>
    Task<bool> TryAddAsync(DelegationConsent consent, CancellationToken cancellationToken);

    /// <summary>
    /// Whether <paramref name="userId"/> agreed for <paramref name="applicationId"/> through exactly
    /// <paramref name="origin"/>: what a sign-in through that program needs.
    /// </summary>
    Task<bool> ExistsAsync(Guid userId, Guid applicationId, RedirectOrigin origin, CancellationToken cancellationToken);

    /// <summary>
    /// Whether <paramref name="userId"/> agreed for <paramref name="applicationId"/> through any
    /// program address: what the token exchange can ask, since a session does not record the
    /// address it was signed in through.
    /// </summary>
    Task<bool> ExistsForAnyOriginAsync(Guid userId, Guid applicationId, CancellationToken cancellationToken);
}
