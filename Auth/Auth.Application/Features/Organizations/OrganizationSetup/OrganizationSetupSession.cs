using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Authorize;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Organizations.OrganizationSetup;

/// <summary>
/// What both organization-setup endpoints establish before anything else: who
/// the user is, by the single sign-on session, and which application asked.
/// </summary>
/// <remarks>
/// The session and the request it serves are checked by <see cref="PendingAuthorizationSignIn"/>,
/// the one rule every accounts step inside an authorize request obeys (OI-150; the consent page of
/// OI-293 P5 is the other step): the IdP session cookie, not the accounts app's bearer token, a
/// well-formed handle of a live request of this application, and for <c>prompt=login</c> a sign-in
/// after the request and within the finish window. A request without <c>login</c> keeps plain single
/// sign-on. This step keeps that rule's leniency for a page without a usable handle
/// (<see cref="PendingRequestHandleRule.MayBeAbsent"/>): the handle switch off, a page older than
/// the rule, or a handle removed from the address answers as before; that gap closes with the
/// legacy shape (SUNSET(OI-145)) and the IdP session lifetime.
/// <para>
/// Then, once the application is known to offer the step, the application's demands on the
/// session (<see cref="MeetsApplicationDemandsAsync"/>, OI-301), as authorize applies them before
/// it sends anyone here (D-T3 A): its two-step requirement under <c>Enforce</c>, and its
/// re-authentication window. They apply with a handle, without one and with a malformed one: the
/// leniency above is about which request the page serves, not about the session's strength.
/// </para>
/// </remarks>
public class OrganizationSetupSession
{
    private const string Step = "Organization step";

    private readonly PendingAuthorizationSignIn _signIn;
    private readonly IIdpSessionReader _idpSessionReader;
    private readonly IApplicationRepository _applicationRepository;
    private readonly OrganizationCreatorRoleCheck _creatorRoleCheck;
    private readonly IApplicationMfaPolicy _applicationMfaPolicy;
    private readonly IdentityProviderSettings _idpSettings;
    private readonly TimeProvider _clock;
    private readonly ILogger<OrganizationSetupSession> _logger;

    public OrganizationSetupSession(
        IIdpSessionReader idpSessionReader,
        ICredentialHasher credentialHasher,
        IUserRepository userRepository,
        IApplicationRepository applicationRepository,
        OrganizationCreatorRoleCheck creatorRoleCheck,
        IApplicationMfaPolicy applicationMfaPolicy,
        IAuthorizationRequestRepository authorizationRequestRepository,
        IOptionsSnapshot<IdentityProviderSettings> idpSettings,
        TimeProvider timeProvider,
        ILogger<OrganizationSetupSession> logger)
    {
        // The shared rule, built from what this step already takes, so its log lines keep this
        // step's category.
        _signIn = new PendingAuthorizationSignIn(
            idpSessionReader, credentialHasher, userRepository, authorizationRequestRepository,
            idpSettings, timeProvider, logger);
        _idpSessionReader = idpSessionReader;
        _applicationRepository = applicationRepository;
        _creatorRoleCheck = creatorRoleCheck;
        _applicationMfaPolicy = applicationMfaPolicy;
        _idpSettings = idpSettings.Value;
        _clock = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// The user the IdP session cookie belongs to, when the session is valid, the
    /// account may still sign in, and the sign-in still answers the page's stored
    /// request; null otherwise (the caller answers 401).
    /// </summary>
    /// <remarks>
    /// The session check alone: it applies none of the application's demands. An endpoint
    /// resolves <see cref="ResolveSignInAsync"/>, then <see cref="ResolveContextAsync"/>, then
    /// <see cref="MeetsApplicationDemandsAsync"/>, before it answers or writes anything about
    /// the person (OI-301).
    /// </remarks>
    /// <param name="idpSessionToken">The plain IdP session cookie value, if present.</param>
    /// <param name="clientId">The application code the page carries.</param>
    /// <param name="authorizationRequestHandle">
    /// The handle of the stored authorize request the page serves, if it sent one.
    /// A malformed handle counts as none. A well-formed one that names no live
    /// request of this application answers nothing (the request it named can no
    /// longer be resumed, so the person loses nothing by signing in again).
    /// </param>
    /// <param name="mode">
    /// What the read of the session may write (OI-154): the page's state is a
    /// query and writes nothing; the step ends a session found idle, and records
    /// its use itself once it will run (<see cref="RecordUseAsync"/>). Either way
    /// a session gone idle answers nothing.
    /// </param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    public async Task<User?> ResolveUserAsync(
        string? idpSessionToken,
        string? clientId,
        string? authorizationRequestHandle,
        IdpSessionReadMode mode,
        CancellationToken cancellationToken) =>
        (await ResolveSignInAsync(idpSessionToken, clientId, authorizationRequestHandle, mode, cancellationToken))?.User;

    /// <summary>
    /// As <see cref="ResolveUserAsync"/>, with the IdP session the user was
    /// resolved from: what the application's demands read
    /// (<see cref="MeetsApplicationDemandsAsync"/>), and what the step records
    /// a use of once it will run.
    /// </summary>
    public async Task<OrganizationSetupSignIn?> ResolveSignInAsync(
        string? idpSessionToken,
        string? clientId,
        string? authorizationRequestHandle,
        IdpSessionReadMode mode,
        CancellationToken cancellationToken)
    {
        var step = await _signIn.ResolveAsync(
            idpSessionToken, clientId, authorizationRequestHandle,
            PendingRequestHandleRule.MayBeAbsent, mode, Step, cancellationToken);

        return step is null ? null : new OrganizationSetupSignIn(step.User, step.Session);
    }

    /// <summary>
    /// Records the step's use of the IdP session it was resolved from (OI-154).
    /// Called only once every check passed, so a refused step keeps nothing alive,
    /// as a refused authorize keeps nothing alive.
    /// </summary>
    /// <returns>False when the session ended since it was read: no session.</returns>
    public Task<bool> RecordUseAsync(OrganizationSetupSignIn signIn, CancellationToken cancellationToken) =>
        _idpSessionReader.RecordUseAsync(signIn.IdpSessionId, cancellationToken);

    /// <summary>
    /// The application and its creator role, when the application offers
    /// organization creation right now
    /// (<c>Organization.CreationFromApplicationUnavailable</c> otherwise). A fact
    /// about the application, which authorize tells before anyone signs in; it
    /// reads nothing about the person.
    /// </summary>
    public async Task<ErrorOr<OrganizationSetupContext>> ResolveContextAsync(
        string? clientId,
        CancellationToken cancellationToken)
    {
        var application = string.IsNullOrWhiteSpace(clientId)
            ? null
            : await _applicationRepository.GetByCodeAsync(clientId, cancellationToken);

        var creatorRoleId = application is null
            ? null
            : await _creatorRoleCheck.GetAvailableCreatorRoleAsync(application, cancellationToken);

        if (application is null || creatorRoleId is not Guid roleId)
        {
            return OrganizationErrors.CreationFromApplicationUnavailable;
        }

        return new OrganizationSetupContext(application, roleId);
    }

    /// <summary>
    /// Whether the session meets the application's demands, as authorize applies them before it
    /// sends anyone to this step (D-T3 A, OI-301): its two-step requirement under <c>Enforce</c>,
    /// then its re-authentication window. False is the caller's 401, whose sign-in path brings the
    /// request back to authorize, which decides again. Both endpoints ask it before they read or
    /// answer anything more about the person (the email included), and the step before it writes
    /// or records a use of the session.
    /// </summary>
    /// <remarks>
    /// The same expressions as the consent page (<c>DelegationConsentPage</c>). Under
    /// <c>Monitor</c>, or an unrecognised value, the two-step requirement refuses nothing and this
    /// step logs nothing about it: authorize already wrote its <c>app-mfa.</c> line for this
    /// sign-in, and a second one would inflate the counts the operator reads before
    /// <c>Enforce</c>. A refusal is one plain line, never an <c>app-mfa.</c> signal, for the same
    /// reason. The request's own <c>max_age</c> is not applied: whoever starts the request chooses
    /// it, authorize applies it again on the resume before any code, and the page may serve no
    /// stored request at all.
    /// </remarks>
    /// <param name="signIn">The person and the IdP session from <see cref="ResolveSignInAsync"/>.</param>
    /// <param name="application">The application from <see cref="ResolveContextAsync"/>.</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    public async Task<bool> MeetsApplicationDemandsAsync(
        OrganizationSetupSignIn signIn,
        Auth.Domain.Entities.Application application,
        CancellationToken cancellationToken)
    {
        var user = signIn.User;

        var secondStep = await _applicationMfaPolicy.EvaluateAsync(
            application.RequireTwoFactor, user.Id, signIn.Session.Methods, cancellationToken);
        if (secondStep != ApplicationMfaRequirement.None &&
            _idpSettings.ApplicationMfaEnforcementInForce == ApplicationMfaEnforcementMode.Enforce)
        {
            _logger.LogInformation(
                "{Step} for client {ClientId} refused: the session of user {UserId} has not met the application's two-step requirement ({Requirement})",
                Step, application.Code, user.Id, secondStep);
            return false;
        }

        if (SessionFreshness.IsTooOld(
                signIn.Session.CreatedAt, _clock.GetUtcNow().UtcDateTime, application.ReauthenticationMaxAgeMinutes, maxAgeSeconds: null))
        {
            _logger.LogInformation(
                "{Step} for client {ClientId} refused: the sign-in of user {UserId} is older than the application's re-authentication window",
                Step, application.Code, user.Id);
            return false;
        }

        return true;
    }
}

/// <summary>
/// The user the step acts for, and the IdP session they were resolved from: what it proved and
/// when its sign-in happened, for the application's demands.
/// </summary>
public sealed record OrganizationSetupSignIn(User User, IdpSession Session)
{
    /// <summary>The IdP session's id, for the step to record its use.</summary>
    public Guid IdpSessionId => Session.Id;
}

/// <summary>The application asking for the step, and its usable creator role.</summary>
public sealed record OrganizationSetupContext(
    Auth.Domain.Entities.Application Application,
    Guid CreatorRoleId);
