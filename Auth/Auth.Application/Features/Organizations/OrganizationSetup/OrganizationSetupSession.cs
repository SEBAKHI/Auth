using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Authorize;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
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
/// </remarks>
public class OrganizationSetupSession
{
    private const string Step = "Organization step";

    private readonly PendingAuthorizationSignIn _signIn;
    private readonly IIdpSessionReader _idpSessionReader;
    private readonly IApplicationRepository _applicationRepository;
    private readonly OrganizationCreatorRoleCheck _creatorRoleCheck;

    public OrganizationSetupSession(
        IIdpSessionReader idpSessionReader,
        ICredentialHasher credentialHasher,
        IUserRepository userRepository,
        IApplicationRepository applicationRepository,
        OrganizationCreatorRoleCheck creatorRoleCheck,
        IAuthorizationRequestRepository authorizationRequestRepository,
        IOptionsSnapshot<IdentityProviderSettings> idpSettings,
        TimeProvider timeProvider,
        ILogger<OrganizationSetupSession> logger)
    {
        // The shared rule, built from what this step already takes, so its log lines keep this
        // step's category and every caller of this constructor stays as it was.
        _signIn = new PendingAuthorizationSignIn(
            idpSessionReader, credentialHasher, userRepository, authorizationRequestRepository,
            idpSettings, timeProvider, logger);
        _idpSessionReader = idpSessionReader;
        _applicationRepository = applicationRepository;
        _creatorRoleCheck = creatorRoleCheck;
    }

    /// <summary>
    /// The user the IdP session cookie belongs to, when the session is valid, the
    /// account may still sign in, and the sign-in still answers the page's stored
    /// request; null otherwise (the caller answers 401).
    /// </summary>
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
    /// resolved from, for the step to record its use once it will run.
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

        return step is null ? null : new OrganizationSetupSignIn(step.User, step.IdpSessionId);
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
    /// organization creation right now, and, when <paramref name="requireConfirmedEmail"/>
    /// is set, the user's email is proven. The checks run in this order, each
    /// with its own code.
    /// </summary>
    /// <param name="requireConfirmedEmail">
    /// True for the step itself. The page's state asks without it, so it can
    /// offer the confirmation instead of a refusal with nothing to act on.
    /// </param>
    public async Task<ErrorOr<OrganizationSetupContext>> ResolveContextAsync(
        User user,
        string? clientId,
        bool requireConfirmedEmail,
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

        // No organization before the email is proven (owner decision D-63-4).
        if (requireConfirmedEmail && !user.EmailConfirmed)
        {
            return UserErrors.EmailNotConfirmed;
        }

        return new OrganizationSetupContext(application, roleId);
    }
}

/// <summary>The user the step acts for, and the IdP session they were resolved from.</summary>
public sealed record OrganizationSetupSignIn(User User, Guid IdpSessionId);

/// <summary>The application asking for the step, and its usable creator role.</summary>
public sealed record OrganizationSetupContext(
    Auth.Domain.Entities.Application Application,
    Guid CreatorRoleId);
