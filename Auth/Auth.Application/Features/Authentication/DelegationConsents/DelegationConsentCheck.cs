using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;

namespace Auth.Application.Features.Authentication.DelegationConsents;

/// <summary>What a sign-in needs, as far as the person's agreement to delegation goes.</summary>
public enum DelegationConsentStatus
{
    /// <summary>The application acts for nobody elsewhere: nothing is asked, nothing was read beyond that.</summary>
    NotRequired,

    /// <summary>The person agreed for this application through this program address.</summary>
    Given,

    /// <summary>The application acts for its users, and the person has not agreed for this program address.</summary>
    Missing,

    /// <summary>
    /// The application acts for its users, and the request's redirect URI yields no origin that can
    /// be kept (not an absolute http or https address, or an origin too long for the column).
    /// </summary>
    OriginUnusable,
}

/// <summary>
/// Whether a person's sign-in to an application needs their agreement first (OI-293 P5, owner
/// decisions Q4 (a) and Q8 (a)). Every actor application needs it, and only those: an application
/// that holds an unrevoked delegation key, by the one actor rule of
/// <see cref="IApplicationDelegationGrantRepository.FindActorCodeAsync"/>. No switch: an
/// application stops needing it only when it holds no such key, and then it can exchange nothing.
/// </summary>
public class DelegationConsentCheck
{
    private readonly IApplicationDelegationGrantRepository _delegationGrants;
    private readonly IDelegationConsentRepository _consents;

    public DelegationConsentCheck(
        IApplicationDelegationGrantRepository delegationGrants,
        IDelegationConsentRepository consents)
    {
        _delegationGrants = delegationGrants;
        _consents = consents;
    }

    /// <summary>
    /// The status of <paramref name="userId"/>'s sign-in to <paramref name="applicationId"/>
    /// through <paramref name="redirectUri"/>: one indexed read for every application, a second
    /// only for an actor application.
    /// </summary>
    /// <param name="applicationId">The application signed in to.</param>
    /// <param name="userId">The person.</param>
    /// <param name="redirectUri">The request's redirect URI, already validated or stored by authorize.</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    public async Task<DelegationConsentStatus> EvaluateAsync(
        Guid applicationId, Guid userId, string redirectUri, CancellationToken cancellationToken)
    {
        if (await _delegationGrants.FindActorCodeAsync(applicationId, cancellationToken) is null)
        {
            return DelegationConsentStatus.NotRequired;
        }

        if (!RedirectOrigin.TryFrom(redirectUri, out var origin))
        {
            return DelegationConsentStatus.OriginUnusable;
        }

        return await _consents.ExistsForAnyOriginAsync(userId, applicationId, cancellationToken) // BREAK B1
            ? DelegationConsentStatus.Given
            : DelegationConsentStatus.Missing;
    }
}
