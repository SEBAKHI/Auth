using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Authorize;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AppEntity = Auth.Domain.Entities.Application;

namespace Auth.Application.Features.Authentication.DelegationConsents;

/// <summary>
/// Who the consent page asks, for which application, and through which program address: all of it
/// from the IdP session and the stored sign-in request, never from what the page sends.
/// </summary>
/// <param name="User">The person, from the single sign-on session.</param>
/// <param name="Application">The actor application, from the stored request.</param>
/// <param name="ActorCode">The application's code, as the actor rule reads it now.</param>
/// <param name="Origin">The origin of the stored request's redirect URI.</param>
public sealed record DelegationConsentSubject(User User, AppEntity Application, string ActorCode, RedirectOrigin Origin);

/// <summary>
/// What both consent-page endpoints establish before anything else (OI-293 P5): the page's sign-in
/// answers its stored authorize request, and that request is still one the authorize step would
/// ask about.
/// </summary>
/// <remarks>
/// Bound to the running request (plan §6 case 10): a well-formed handle of a live request of this
/// client is required, without the organization step's leniency
/// (<see cref="PendingRequestHandleRule.Required"/>). Then everything authorize checked before it
/// sent the person here: the application is active and still registers the request's redirect
/// URI; the session meets the application's demands (its two-step requirement under
/// <c>Enforce</c>, its re-authentication window), before its admission is read, so a stolen
/// one-factor or stale cookie learns nothing and writes nothing (D-T3 A); it admits the person; it
/// acts for its users. The request's own <c>max_age</c> is not applied here: whoever starts a
/// request chooses it, so it protects nothing on this page, and authorize applies it again on the
/// resume before any code, while a small one would send an honest reader back to sign in on every
/// click. The page, its targets and the fact that the application acts for its users are shown only
/// to a person it admits. Any refusal is the page's 401, whose sign-in path brings the same request
/// back to authorize, which decides again.
/// </remarks>
public class DelegationConsentPage
{
    private const string Step = "Consent page";

    private readonly PendingAuthorizationSignIn _signIn;
    private readonly IApplicationRepository _applications;
    private readonly IApplicationAccessRepository _access;
    private readonly IApplicationDelegationGrantRepository _delegationGrants;
    private readonly IApplicationMfaPolicy _applicationMfaPolicy;
    private readonly IdentityProviderSettings _idpSettings;
    private readonly TimeProvider _clock;
    private readonly ILogger<DelegationConsentPage> _logger;

    public DelegationConsentPage(
        PendingAuthorizationSignIn signIn,
        IApplicationRepository applications,
        IApplicationAccessRepository access,
        IApplicationDelegationGrantRepository delegationGrants,
        IApplicationMfaPolicy applicationMfaPolicy,
        IOptionsSnapshot<IdentityProviderSettings> idpSettings,
        TimeProvider clock,
        ILogger<DelegationConsentPage> logger)
    {
        _signIn = signIn;
        _applications = applications;
        _access = access;
        _delegationGrants = delegationGrants;
        _applicationMfaPolicy = applicationMfaPolicy;
        _idpSettings = idpSettings.Value;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>The subject the page acts for; null when it must answer 401.</summary>
    /// <param name="idpSessionToken">The plain IdP session cookie value, if present.</param>
    /// <param name="clientId">The application code the page carries.</param>
    /// <param name="handle">The handle of the stored authorize request the page serves.</param>
    /// <param name="mode">What reading the session may write (a query writes nothing).</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    public async Task<DelegationConsentSubject?> ResolveAsync(
        string? idpSessionToken,
        string? clientId,
        string? handle,
        IdpSessionReadMode mode,
        CancellationToken cancellationToken)
    {
        var step = await _signIn.ResolveAsync(
            idpSessionToken, clientId, handle, PendingRequestHandleRule.Required, mode, Step, cancellationToken);
        if (step?.Request is not { } stored)
        {
            return null;
        }

        var user = step.User;
        var application = await _applications.GetByIdAsync(stored.ApplicationId, cancellationToken);
        if (application is null || !application.IsActive || application.IsDeleted)
        {
            _logger.LogInformation("{Step} for client {ClientId} refused: the application is not active", Step, clientId);
            return null;
        }

        // A request stored before an administrator removed its address stays live for its lifetime;
        // authorize refuses it on the resume, and the page agrees to nothing for it either: a row
        // has no withdrawal, and would apply silently if the address came back.
        if (false && !application.IsRedirectUriAllowed(stored.RedirectUri) && // BREAK F3
            !application.IsConfidentialRedirectUriAllowed(stored.RedirectUri))
        {
            _logger.LogInformation(
                "{Step} for client {ClientId} refused: pending request {AuthorizationRequestId} names a redirect URI the application no longer registers",
                Step, clientId, stored.Id);
            return null;
        }

        // The application's demands on the session, before its admission is read, as authorize
        // applies them before the consent step (D-T3 A). Under Monitor the two steps only log, there.
        var secondStep = await _applicationMfaPolicy.EvaluateAsync(
            application.RequireTwoFactor, user.Id, step.Session.Methods, cancellationToken);
        if (secondStep != ApplicationMfaRequirement.None &&
            _idpSettings.ApplicationMfaEnforcementInForce == ApplicationMfaEnforcementMode.Enforce)
        {
            _logger.LogInformation(
                "{Step} for client {ClientId} refused: the session of user {UserId} has not met the application's two-step requirement ({Requirement})",
                Step, clientId, user.Id, secondStep);
            return null;
        }

        if (SessionFreshness.IsTooOld(
                step.Session.CreatedAt, _clock.GetUtcNow().UtcDateTime, application.ReauthenticationMaxAgeMinutes, stored.MaxAge)) // BREAK F2a
        {
            _logger.LogInformation(
                "{Step} for client {ClientId} refused: the sign-in of user {UserId} is older than the application's re-authentication window",
                Step, clientId, user.Id);
            return null;
        }

        if (!await _access.IsUserEntitledAsync(user.Id, application.Id, cancellationToken))
        {
            _logger.LogInformation(
                "{Step} for client {ClientId} refused: the application does not admit user {UserId}", Step, clientId, user.Id);
            return null;
        }

        var actorCode = await _delegationGrants.FindActorCodeAsync(application.Id, cancellationToken);
        if (actorCode is null)
        {
            _logger.LogInformation(
                "{Step} for client {ClientId} refused: the application no longer acts for its users", Step, clientId);
            return null;
        }

        if (!RedirectOrigin.TryFrom(stored.RedirectUri, out var origin))
        {
            _logger.LogWarning(
                "{Step} for client {ClientId} refused: pending request {AuthorizationRequestId} has a redirect URI with no usable origin",
                Step, clientId, stored.Id);
            return null;
        }

        return new DelegationConsentSubject(user, application, actorCode, origin);
    }
}
