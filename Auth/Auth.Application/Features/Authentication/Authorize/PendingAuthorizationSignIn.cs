using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Authentication.Authorize;

/// <summary>
/// Whether an accounts step an authorize request sent the browser to must name that request.
/// </summary>
public enum PendingRequestHandleRule
{
    /// <summary>
    /// A missing or malformed handle passes, as before handles existed: the organization step,
    /// whose page may be older than the rule or reached with the handle switch off. A gap that
    /// closes with the legacy shape (SUNSET(OI-145)) and the IdP session lifetime.
    /// </summary>
    MayBeAbsent,

    /// <summary>
    /// Only a well-formed handle of a live request of this client passes: the consent page
    /// (OI-293 P5), which authorize reaches only with a stored request and whose answer must be
    /// bound to it.
    /// </summary>
    Required,
}

/// <summary>
/// The person an accounts step acts for, the IdP session they were resolved from (what it proved,
/// and when its sign-in happened), and the stored authorize request the step serves (null only
/// under <see cref="PendingRequestHandleRule.MayBeAbsent"/> without a usable handle).
/// </summary>
public sealed record PendingAuthorizationStep(User User, IdpSession Session, AuthorizationRequest? Request)
{
    /// <summary>The IdP session's id, for a step that records its use.</summary>
    public Guid IdpSessionId => Session.Id;
}

/// <summary>
/// What every accounts step inside an authorize request checks before it shows or writes anything:
/// that the single sign-on session in this browser still answers the authorize request the page
/// serves (OI-150). The organization step and the consent page (OI-293 P5) both use it.
/// </summary>
/// <remarks>
/// The IdP session cookie, not the accounts app's bearer token, on purpose: the authorize endpoint
/// trusts only that cookie, so reading it here makes a step act for exactly the person authorize
/// will issue the code to. The two sessions have different lifetimes and may belong to different
/// accounts.
/// <para>
/// The step obeys the rules authorize applies to a fresh sign-in. The session is live and its
/// account may still renew credentials. A well-formed handle must name a live stored request of
/// this client, else nothing answers. When that request demanded a sign-in (<c>prompt=login</c>),
/// only a sign-in made after the request was stored, and no older than
/// <see cref="IdentityProviderSettings.StepUpFinishWindow"/>, answers. In every refusal the page's
/// 401 path signs the person in again for the same request, so a page left open, or brought back
/// with the Back button, does not list or write anything for the person who left it.
/// </para>
/// </remarks>
public class PendingAuthorizationSignIn
{
    private readonly IIdpSessionReader _idpSessionReader;
    private readonly ICredentialHasher _credentialHasher;
    private readonly IUserRepository _userRepository;
    private readonly IAuthorizationRequestRepository _authorizationRequestRepository;
    private readonly IdentityProviderSettings _idpSettings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    public PendingAuthorizationSignIn(
        IIdpSessionReader idpSessionReader,
        ICredentialHasher credentialHasher,
        IUserRepository userRepository,
        IAuthorizationRequestRepository authorizationRequestRepository,
        IOptionsSnapshot<IdentityProviderSettings> idpSettings,
        TimeProvider timeProvider,
        ILogger<PendingAuthorizationSignIn> logger)
        : this(idpSessionReader, credentialHasher, userRepository, authorizationRequestRepository, idpSettings, timeProvider, (ILogger)logger)
    {
    }

    /// <summary>
    /// For a step that logs under its own category: the organization step builds its check from
    /// the dependencies it already takes, so its log lines keep the step's category (its own
    /// constructor took the application's two-step policy in OI-301).
    /// </summary>
    internal PendingAuthorizationSignIn(
        IIdpSessionReader idpSessionReader,
        ICredentialHasher credentialHasher,
        IUserRepository userRepository,
        IAuthorizationRequestRepository authorizationRequestRepository,
        IOptionsSnapshot<IdentityProviderSettings> idpSettings,
        TimeProvider timeProvider,
        ILogger logger)
    {
        _idpSessionReader = idpSessionReader;
        _credentialHasher = credentialHasher;
        _userRepository = userRepository;
        _authorizationRequestRepository = authorizationRequestRepository;
        _idpSettings = idpSettings.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// The person, session and stored request the step acts for; null when the step must answer
    /// 401 (no live session, an account that may not renew, or a sign-in that no longer answers
    /// the request the page names, see the remarks).
    /// </summary>
    /// <param name="idpSessionToken">The plain IdP session cookie value, if present.</param>
    /// <param name="clientId">The application code the page carries.</param>
    /// <param name="handle">The handle of the stored authorize request the page serves, if sent.</param>
    /// <param name="rule">Whether the page must name a stored request.</param>
    /// <param name="mode">
    /// What the read of the session may write (OI-154): a page's state is a query and writes
    /// nothing; a step ends a session found idle. Either way a session gone idle answers nothing.
    /// </param>
    /// <param name="step">The step's name, for the log line of a refusal.</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    public async Task<PendingAuthorizationStep?> ResolveAsync(
        string? idpSessionToken,
        string? clientId,
        string? handle,
        PendingRequestHandleRule rule,
        IdpSessionReadMode mode,
        string step,
        CancellationToken cancellationToken)
    {
        var session = await _idpSessionReader.FindLiveAsync(idpSessionToken, mode, cancellationToken);
        if (session is null)
        {
            return null;
        }

        var user = await _userRepository.GetByIdAsync(session.UserId, cancellationToken);
        if (user is null || !user.CanRenewCredentials())
        {
            return null;
        }

        if (!AuthorizationRequestHandle.IsWellFormed(handle))
        {
            if (rule == PendingRequestHandleRule.Required)
            {
                _logger.LogInformation(
                    "{Step} for client {ClientId} refused: no well-formed handle of a pending request", step, clientId);
                return null;
            }

            return new PendingAuthorizationStep(user, session, Request: null);
        }

        var stored = await AnsweredRequestAsync(session, clientId, handle, step, cancellationToken);
        return stored is null ? null : new PendingAuthorizationStep(user, session, stored);
    }

    /// <summary>
    /// The stored request <paramref name="handle"/> names, when it is live, of this client, and,
    /// for a request that demanded a fresh sign-in, answered by <paramref name="session"/>: minted
    /// after the request was stored and within the finish window, the two rules the authorize
    /// endpoint applies to that demand. Null otherwise.
    /// </summary>
    private async Task<AuthorizationRequest?> AnsweredRequestAsync(
        IdpSession session, string? clientId, string handle, string step, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var stored = await _authorizationRequestRepository.GetLiveByHandleHashAsync(
            _credentialHasher.Candidates(CredentialPurpose.AuthorizationRequestHandle, handle), now, cancellationToken);

        if (stored is null || !stored.IsLive(now) || !stored.IsFor(clientId))
        {
            // The page outlived its request (or the address was edited): its resume ends on
            // "sign-in request expired" anyway, so nothing is lost by asking to sign in, and
            // nothing is listed for whoever is at the keyboard.
            _logger.LogInformation(
                "{Step} for client {ClientId} refused: the handle names no live request of this application",
                step, clientId);
            return null;
        }

        if (!PromptValues.TryParse(stored.Prompt, out var prompt) || !prompt.Login)
        {
            return stored;
        }

        if (session.CreatedAt >= stored.CreatedAt &&
            _idpSettings.IsWithinStepUpFinishWindow(session.CreatedAt, now))
        {
            return stored;
        }

        _logger.LogInformation(
            "{Step} for client {ClientId} refused: no sign-in after pending request {AuthorizationRequestId} within the finish window",
            step, clientId, stored.Id);
        return null;
    }
}
