using Auth.Application.Interfaces;
using Auth.Application.Configuration;
using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using RefreshTokenEntity = Auth.Domain.Entities.RefreshToken;
using Auth.Application.DTOs;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.ValueObjects;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Authentication.RefreshToken;

/// <summary>
/// Handler for the refresh token command.
/// </summary>
public class RefreshTokenCommandHandler : IRequestHandler<RefreshTokenCommand, ErrorOr<TokenResponse>>
{
    private readonly IUserRepository _userRepository;
    private readonly IRefreshTokenRepository _refreshTokenRepository;
    private readonly ITokenClaimsResolver _tokenClaimsResolver;
    private readonly IPlatformMfaPolicy _platformMfaPolicy;
    private readonly IApplicationRepository _applicationRepository;
    private readonly IApplicationAccessRepository _applicationAccessRepository;
    private readonly IJwtTokenService _jwtTokenService;
    private readonly ICredentialHasher _credentialHasher;
    private readonly IUserSessionRepository _sessionRepository;
    private readonly ICredentialRevocationService _credentialRevocation;
    private readonly IIdpSessionReader _idpSessionReader;
    private readonly IClientAuthenticator _clientAuthenticator;
    private readonly IPublisher _publisher;
    private readonly JwtSettings _jwtSettings;
    private readonly IdentityProviderSettings _idpSettings;
    private readonly ILogger<RefreshTokenCommandHandler> _logger;

    public RefreshTokenCommandHandler(
        IUserRepository userRepository,
        IRefreshTokenRepository refreshTokenRepository,
        ITokenClaimsResolver tokenClaimsResolver,
        IPlatformMfaPolicy platformMfaPolicy,
        IApplicationRepository applicationRepository,
        IApplicationAccessRepository applicationAccessRepository,
        IJwtTokenService jwtTokenService,
        ICredentialHasher credentialHasher,
        IUserSessionRepository sessionRepository,
        ICredentialRevocationService credentialRevocation,
        IIdpSessionReader idpSessionReader,
        IClientAuthenticator clientAuthenticator,
        IPublisher publisher,
        IOptionsSnapshot<JwtSettings> jwtSettings,
        IOptionsSnapshot<IdentityProviderSettings> idpSettings,
        ILogger<RefreshTokenCommandHandler> logger)
    {
        _userRepository = userRepository;
        _refreshTokenRepository = refreshTokenRepository;
        _tokenClaimsResolver = tokenClaimsResolver;
        _platformMfaPolicy = platformMfaPolicy;
        _applicationRepository = applicationRepository;
        _applicationAccessRepository = applicationAccessRepository;
        _jwtTokenService = jwtTokenService;
        _credentialHasher = credentialHasher;
        _sessionRepository = sessionRepository;
        _credentialRevocation = credentialRevocation;
        _idpSessionReader = idpSessionReader;
        _clientAuthenticator = clientAuthenticator;
        _publisher = publisher;
        _jwtSettings = jwtSettings.Value;
        _idpSettings = idpSettings.Value;
        _logger = logger;
    }

    public async Task<ErrorOr<TokenResponse>> Handle(RefreshTokenCommand request, CancellationToken cancellationToken)
    {
        // Look the incoming token up by every fingerprint it may be stored under
        var candidates = _credentialHasher.Candidates(CredentialPurpose.RefreshToken, request.RefreshToken);
        var presentedToken = await _refreshTokenRepository.GetByTokenHashAsync(candidates, cancellationToken);

        if (presentedToken == null)
        {
            _logger.LogWarning("Refresh token not found. IP: {IpAddress}", request.IpAddress);
            return AuthErrors.RefreshTokenNotFound;
        }

        // A server-side application's token is bound to its sign-in key (OI-171, CA3): the
        // request authenticates first, before the client_id check, the grace lookup, the
        // revoked, family and reuse branches and any rotation. A bound token presented without
        // the key is refused with nothing changed: not rotated, not counted as reuse, no notice.
        // A copy taken from the server's token store is useless without its private key, and it
        // is no button that signs the person out of everything either.
        var clientAuthenticated = false;
        var assertion = new ClientAssertionRequest(
            request.ClientAssertionType, request.ClientAssertion, request.ClientId, request.IpAddress);
        if (assertion.IsPresent)
        {
            var clientAuthentication = await AuthenticateForTokenAsync(presentedToken, assertion, cancellationToken);
            if (clientAuthentication.IsError)
            {
                return clientAuthentication.Errors;
            }

            clientAuthenticated = true;
        }
        else if (presentedToken.RequiresClientAuthentication)
        {
            _logger.LogWarning(
                "Refresh token of user {UserId}, application {ApplicationId}, is bound to the application's key and was presented without client authentication. IP: {IpAddress}",
                presentedToken.UserId, presentedToken.ApplicationId, request.IpAddress);
            return AuthErrors.InvalidClient;
        }

        // A refresh token is bound to the client it was issued to (RFC 6749 §6).
        // A client_id naming any other client, one this server does not know, one
        // switched off, or any client at all for a first-party token, is refused
        // here: before anything is revoked, rotated or counted as reuse. A request
        // that is wrong about who it is proves nothing about who holds the token.
        // Without a client_id the refresh goes on exactly as before. An authenticated request
        // has proved more than a client_id can: it counts as confirmed for the replay grace.
        var clientConfirmed = clientAuthenticated;
        if (request.ClientId is not null)
        {
            if (!await IsIssuedToClientAsync(presentedToken, request.ClientId, cancellationToken))
            {
                _logger.LogWarning(
                    "Refresh token of user {UserId}, application {ApplicationId}, presented with mismatched client {ClientId}. IP: {IpAddress}",
                    presentedToken.UserId, presentedToken.ApplicationId, request.ClientId, request.IpAddress);
                return AuthErrors.InvalidClient;
            }

            clientConfirmed = true;
        }

        // The live token this request rotates. Normally the presented one; within
        // the replay grace window, the replacement a lost response never delivered.
        var storedToken = presentedToken;
        var answeredFromGrace = false;

        // The renewal as the browser named it (S14), and the token it was already answered
        // with, once this request turns out to be that renewal asked again.
        var renewal = NamedRenewal.Of(request, presentedToken, _credentialHasher);
        string? tokenGivenBefore = null;

        // Check if token is revoked
        if (presentedToken.IsRevoked)
        {
            if (await FindEarlierAnswerAsync(renewal, presentedToken, cancellationToken) is { } earlier)
            {
                (storedToken, tokenGivenBefore) = earlier;
            }
            else if (await FindReplayGraceReplacementAsync(
                request, presentedToken, clientConfirmed, clientAuthenticated, cancellationToken) is { } graceReplacement)
            {
                storedToken = graceReplacement;
                answeredFromGrace = true;
            }
        }

        if (storedToken.IsRevoked)
        {
            // A token that a bulk revocation killed is NOT evidence of theft.
            // Its holder never spent it - this is the account owner's other
            // device finding out that its session was ended elsewhere, whether
            // by a reuse cascade, a "sign out everywhere", a lockout or a
            // deletion. Answer it as what it is: the session is over, sign in
            // again.
            //
            // Treating it as a fresh attack is what made one incident
            // self-perpetuating. Every innocent device that refreshed after a
            // mass revocation triggered ANOTHER mass revocation, which killed
            // whatever session the user had just signed back in to - so signing
            // in on one device knocked out the other, forever, with an alarming
            // e-mail each time. Reproduced end to end against a live API before
            // this branch existed.
            if (storedToken.WasTerminatedInBulk)
            {
                _logger.LogInformation(
                    "Refresh rejected for user {UserId}: this session was already ended ({Reason}). IP: {IpAddress}",
                    storedToken.UserId, storedToken.ReasonRevoked, request.IpAddress);

                return AuthErrors.RefreshTokenRevoked;
            }

            // The family rule. A rotated token whose session no longer holds a
            // single live refresh token belongs to a family that is dead: the
            // first detection revoked every token of the user, and a sign-out or
            // a lockout revoked that session's. Presenting it again gives a thief
            // nothing, so it is answered like a bulk revocation, with no second
            // cascade and no second alarm. Without this, one stolen,
            // already-rotated token is a button that signs the user out of
            // everything, the sign-in page included, each time it is pressed.
            //
            // Decided from the refresh tokens, not from the session row: an ending
            // commits the row first and revokes its tokens after, so an ended row
            // can still have a live token in its family for a moment, and a rotated
            // token presented beside a live one is what this branch exists to
            // catch. A token with no session, or whose family cannot be read, still
            // cascades: the safe side.
            if (await IsFamilyDeadAsync(storedToken, cancellationToken))
            {
                _logger.LogInformation(
                    "Refresh rejected for user {UserId}: a rotated token of session {SessionId}, which holds no live refresh token any more, was presented again. IP: {IpAddress}",
                    storedToken.UserId, storedToken.SessionId, request.IpAddress);

                return AuthErrors.RefreshTokenRevoked;
            }

            return await RevokeForReuseAsync(storedToken.UserId, request.IpAddress);
        }

        // Check if token is expired
        if (storedToken.IsExpired())
        {
            _logger.LogWarning("Refresh token expired for user {UserId}. IP: {IpAddress}",
                storedToken.UserId, request.IpAddress);
            return AuthErrors.RefreshTokenExpired;
        }

        // Get the user
        var user = await _userRepository.GetByIdAsync(storedToken.UserId, cancellationToken);
        if (user == null)
        {
            _logger.LogError("User {UserId} not found for valid refresh token", storedToken.UserId);
            return UserErrors.NotFound(storedToken.UserId);
        }

        // Check the user may still be issued credentials. Not a check of the
        // Locked status alone (the old IsLockedOut(), since removed), which let a
        // deactivated account renew forever.
        if (!user.CanRenewCredentials())
        {
            var revoked = await _refreshTokenRepository.RevokeAllForUserAsync(
                user.Id,
                null, // revokedBy - system action
                "User account locked",
                cancellationToken);

            // Every application holding one of the ended sessions is told (OI-155 PR B2,
            // D-B2-5 (a)), but not of the session that asked: its application learns from this
            // answer (amendment A-D5).
            var asked = revoked.Sessions.Where(s => s.SessionId == storedToken.SessionId).ToList();
            await _credentialRevocation.NotifySessionsEndedAsync(
                user.Id, [.. revoked.Sessions.Except(asked)], SessionEndOrigin.Elsewhere, triggeredBy: null);
            await _credentialRevocation.NotifySessionsEndedAsync(
                user.Id, asked, SessionEndOrigin.ThisApplication, triggeredBy: null);

            return UserErrors.AccountLocked;
        }

        // A sign-in lasts as long as the IdP session it was born with: once that
        // session no longer signs the browser in (revoked, idle, or past its
        // maximum), the chain ends here. Always for a platform app's own sign-in
        // (OI-154, D-74-1 (c)), so "Stay signed in" means the same for both; for an
        // application's, while ApplicationSessionsEndWithSsoSession is on (the tree
        // model, OI-155, D-155-9), so it no longer outlives the browser's SSO
        // session. An explicit sign-out reaches the chain at once (single logout);
        // this reaches it at its next refresh, whatever ended the session. An
        // unlinked token (NULL) refreshes as before: one from before the link
        // existed, one from a sign-in without an Origin (a server or the SDK, D-74-3
        // (a)), and one whose sign-in failed to mint its IdP session (best effort,
        // rare), which therefore stays untied for its refresh lifetime. A read that
        // throws fails this refresh and ends nothing; the next one decides.
        // The session this refresh asked about and found live is kept: its rate-limit
        // identity goes back with the new tokens (OI-326 PR D). A refresh that does not
        // ask gives none.
        IdpSession? confirmedIdpSession = null;
        if ((storedToken.ApplicationId is null || _idpSettings.ApplicationSessionsEndWithSsoSession) &&
            storedToken.IdpSessionId is { } idpSessionId)
        {
            confirmedIdpSession = await _idpSessionReader.FindLiveByIdAsync(idpSessionId, cancellationToken);
            if (confirmedIdpSession is null)
            {
                await EndChainOfEndedIdpSessionAsync(storedToken, idpSessionId, request.IpAddress);
                return AuthErrors.RefreshTokenRevoked;
            }
        }

        // A token issued to a specific app (OAuth flow) carries that app on the
        // refresh token; re-mint the same per-app audience so the refreshed token
        // stays valid only for that app. Direct first-party logins have no
        // ApplicationId and keep the platform default audience.
        // A missing (soft-deleted) or inactive app must NOT fall back to the
        // platform audience: that would silently escalate an app-scoped token
        // into one the platform API itself accepts.
        string? audience = null;
        string? scope = null;
        if (storedToken.ApplicationId.HasValue)
        {
            var application = await _applicationRepository.GetByIdAsync(
                storedToken.ApplicationId.Value, cancellationToken);
            if (application is null || !application.IsActive)
            {
                _logger.LogWarning(
                    "Refresh rejected: application {ApplicationId} is deleted or inactive",
                    storedToken.ApplicationId);
                return ApplicationErrors.ApplicationInactive;
            }

            // The resource the token is for (RFC 8707, OI-293 P1): when sent for an application
            // with a resource address, exactly that address. Before the entitlement check and any
            // rotation, so a refused refresh leaves the presented token as it was. Absent is
            // accepted: the token is already bound to this application.
            if (!application.AdmitsTokenResource(request.Resource, request.ResourceRepeated))
            {
                _logger.LogInformation(
                    "Refresh for application {ApplicationId} refused, token untouched: the resource parameter does not name the application's resource address",
                    application.Id);
                return AuthErrors.InvalidTarget;
            }

            // Entitlement is re-checked on every refresh, so withdrawing an
            // invitation takes effect within one access-token lifetime instead
            // of one refresh-token lifetime.
            if (!await _applicationAccessRepository.IsUserEntitledAsync(
                    user.Id, application.Id, cancellationToken))
            {
                // Revoke THIS token only. Losing access to one application must
                // not sign the user out of the others, so no bulk revocation
                // here. The reason is not "Rotated", so WasTerminatedInBulk is
                // true and re-presenting this token answers "session ended"
                // rather than triggering the theft cascade.
                storedToken.Revoke(
                    revokedBy: null, // system action, not an administrator acting now
                    reason: TokenRevocationReasons.ApplicationAccessRevoked);
                await _refreshTokenRepository.UpdateAsync(storedToken, cancellationToken);

                _logger.LogWarning(
                    "Refresh rejected: user {UserId} is no longer entitled to application {ApplicationId}",
                    user.Id, application.Id);

                return ApplicationErrors.AccessDenied;
            }

            // The application's two-step requirement (S23, AM6, D-T10 C): under Enforce a
            // session that never proved two steps ends at its next refresh, so a sign-in made
            // before the requirement was switched on does not outlive it.
            if (await RefuseWithoutTwoStepsAsync(storedToken, application, request.IpAddress, cancellationToken)
                is { } twoStepsRequired)
            {
                return twoStepsRequired;
            }

            audience = application.Code;

            // The stored grant, narrowed to what the application is allowed now:
            // a scope an administrator removed is gone from this refresh on, and
            // a scope added since the sign-in is not picked up (that takes a new
            // authorize). With rotation off the stored row keeps the original
            // grant, so a scope removed and allowed again comes back. A platform
            // token has no application and no scope.
            scope = storedToken.NarrowGrant(application.AllowedScopes).Value;
        }

        // Claims are resolved for the audience this token is scoped to, so a
        // role that belongs to another application cannot ride along.
        var resolved = await _tokenClaimsResolver.ResolveAsync(
            user.Id, storedToken.ApplicationId, cancellationToken);

        // The session row, read BEFORE the mint: what the session proved and when
        // it started are what this token's amr, auth_time and the platform-
        // administrator decision are made from. Every rotated, sibling and grace
        // token of the session shares it through SessionId.
        var session = await ReadSessionAsync(storedToken, cancellationToken);
        var (methods, startedAt) = SessionAuthentication(storedToken, session);

        // The decision every sign-in makes, made again: a factor removed since the
        // sign-in withholds the authority from this refresh on, and a step-up
        // since restores it. An application token is left as it is.
        var mfa = await _platformMfaPolicy.EvaluateAsync(
            user.Id, storedToken.ApplicationId, resolved, methods, cancellationToken);
        var claims = mfa.Claims;

        var authentication = storedToken.ApplicationId is null
            ? new AccessTokenAuthentication(methods, startedAt, mfa.Requirement)
            : AccessTokenAuthentication.Unrecorded;

        // Generate new access token, carrying the stable session id forward so
        // the access token's "sid" stays constant across refreshes.
        // The organization claims too: minted at sign-in only, org_id would
        // vanish from the first refreshed token.
        var accessToken = _jwtTokenService.GenerateAccessToken(
            user, claims.Permissions, claims.RoleCodes, authentication, storedToken.SessionId,
            claims.OrganizationPermissions, audience, scope, claims.Organization);

        // Rotated when rotation is on, unless this same renewal was answered before (S14).
        // What is not rotated is given back as it is: that answer's token, or the presented one.
        var rotates = _jwtSettings.RotateRefreshTokens && tokenGivenBefore is null;
        var newRefreshToken = tokenGivenBefore ?? request.RefreshToken;
        var refreshExpiresIn = (int)_jwtSettings.RefreshTokenLifetime.TotalSeconds;

        if (rotates)
        {
            // A named renewal's token is derived, so that asking again finds it. A grace answer's
            // never is: the spent token does not name it, so nothing could ever find it.
            newRefreshToken = renewal is not null && !answeredFromGrace
                ? renewal.NewToken()
                : _jwtTokenService.GenerateRefreshToken();
            var newJwtId = _jwtTokenService.GetTokenId(accessToken) ?? Guid.NewGuid().ToString();

            // Create new token (only hash is stored, not plain token). It carries
            // the narrowed grant and the IdP session of its chain, and so does a
            // race sibling.
            RefreshTokenEntity RowOf(string token) => RefreshTokenEntity.Create(
                user.Id,
                _credentialHasher.Hash(CredentialPurpose.RefreshToken, token),
                newJwtId,
                storedToken.ApplicationId,
                _jwtSettings.RefreshTokenLifetime,
                request.IpAddress,
                storedToken.DeviceInfo,
                storedToken.SessionId,
                scope,
                storedToken.IdpSessionId,
                // Bound once bound, and bound from the first authenticated refresh of a
                // chain that started public (OI-171, CA5). A race sibling is bound the
                // same way.
                requiresClientAuthentication: storedToken.RequiresClientAuthentication || clientAuthenticated);

            var newRefreshTokenEntity = RowOf(newRefreshToken);

            // Revoke the rotated token and create its replacement in one
            // transaction. A grace answer names no replacement: that is what
            // makes it single-use (a replacement-less rotated token is never
            // eligible again, so the next presentation of it is reuse).
            storedToken.Revoke(
                user.Id,
                TokenRevocationReasons.Rotated,
                answeredFromGrace ? null : newRefreshTokenEntity.TokenHash);

            // The session's row is written first in that transaction, and it is what
            // decides (OI-114): a session that has ended renews nothing. Its expiry
            // slides to the new token's there, so a session in use never reaches the
            // expiry sweep (OI-103).
            var rotation = await _refreshTokenRepository.TryRotateAsync(
                storedToken, newRefreshTokenEntity, cancellationToken);

            if (rotation == RefreshRotationOutcome.SessionEnded)
            {
                return await RefuseEndedSessionAsync(storedToken, request.IpAddress);
            }

            if (rotation == RefreshRotationOutcome.AlreadyRevoked)
            {
                // The same renewal twice at one instant: the other one won, and its answer is
                // this one's too. Asked of the row as the winner left it, never of storedToken,
                // which already names the token this request failed to store.
                if (!answeredFromGrace && renewal is not null
                    && await _refreshTokenRepository.GetByIdAsync(presentedToken.Id, cancellationToken) is { } spent
                    && await FindEarlierAnswerAsync(renewal, spent, cancellationToken) is { } earlier)
                {
                    (storedToken, newRefreshToken) = earlier;
                    rotates = false;
                }
                else
                {
                    // Random, never derived: the spent token does not name a sibling either, and the
                    // same renewal may have lost here twice.
                    newRefreshToken = _jwtTokenService.GenerateRefreshToken();
                    var refusal = await ResolveLostRotationAsync(
                        storedToken, RowOf(newRefreshToken), answeredFromGrace, clientAuthenticated, request.IpAddress, cancellationToken);
                    if (refusal is { } error)
                    {
                        return error;
                    }
                }
            }
            else if (answeredFromGrace && storedToken.ApplicationId is { } applicationId)
            {
                _logger.LogWarning(
                    "RefreshToken.ApplicationReplayGraceUsed: a just-rotated refresh token of application {ApplicationId} was presented again by that application within its grace window and answered once for user {UserId}, session {SessionId}. IP: {IpAddress}",
                    applicationId, user.Id, storedToken.SessionId, request.IpAddress);
            }
            else if (answeredFromGrace)
            {
                _logger.LogWarning(
                    "RefreshToken.ReplayGraceUsed: a just-rotated refresh token was presented again from the first-party cookie within the grace window and answered once for user {UserId}, session {SessionId}. IP: {IpAddress}",
                    user.Id, storedToken.SessionId, request.IpAddress);
            }
        }

        if (rotates)
        {
            _logger.LogDebug("Rotated refresh token for user {UserId}", user.Id);
        }
        else
        {
            // Nothing is rotated, so the write on the session's row is the whole
            // condition of the answer (OI-114): no live row, no new access token.
            // An answer to a renewal asked again is no exception (S14).
            if (storedToken.SessionId is not { } sessionId
                || !await _sessionRepository.TouchOnRefreshAsync(
                    sessionId, user.Id, DateTime.UtcNow, storedToken.ExpiresAt, cancellationToken))
            {
                return await RefuseEndedSessionAsync(storedToken, request.IpAddress);
            }

            if (storedToken.Id != presentedToken.Id)
            {
                _logger.LogInformation(
                    "RefreshToken.RenewalAskedAgain: a renewal was asked again from the first-party cookie under the same id and given the token it was answered with, for user {UserId}, session {SessionId}. IP: {IpAddress}",
                    user.Id, sessionId, request.IpAddress);
            }

            refreshExpiresIn = (int)(storedToken.ExpiresAt - DateTime.UtcNow).TotalSeconds;
        }

        // The refresh is accepted: the person is still at work in the application,
        // so the IdP session that signed them in counts as used (OI-154, D-154-2
        // (b)). Bookkeeping only: it never decides whether a refresh is accepted.
        await RecordIdpSessionUseAsync(storedToken);

        return new TokenResponse
        {
            AccessToken = accessToken,
            RefreshToken = newRefreshToken,
            ExpiresIn = (int)_jwtSettings.AccessTokenLifetime.TotalSeconds,
            RefreshExpiresIn = refreshExpiresIn,
            Scope = scope,
            UserId = user.Id,
            // On every refresh that asked for it (the first-party endpoint) and confirmed its session: the
            // identity then never lapses between two renewals, since it ends no later than the access token
            // minted with it.
            RateLimitIdentity = request.IssuesRateLimitIdentity && confirmedIdpSession is { } live && live.UserId == user.Id
                ? RateLimitIdentityGrant.For(_jwtTokenService, _logger, user.Id, live.ExpiresAt, live.IsPersistent)
                : null
        };
    }

    /// <summary>
    /// The refusal of an application's refresh whose session did not prove the two steps the
    /// application requires (S23, AM6), or null when the refresh may go on. Under
    /// <c>Monitor</c> it is never a refusal: one <c>app-mfa.would-require</c> line, and the
    /// session row read as every refresh reads it (M5).
    /// </summary>
    /// <remarks>
    /// Under <c>Enforce</c> the read IS the decision, so it is not guarded: a failure fails
    /// this refresh and ends nothing, and the next one decides (fail closed, ARR-0751). The
    /// row is read whatever its <c>EndedAt</c> or <c>ExpiresAt</c> say: what the session
    /// proved does not change when the row is swept, and every rotated token of the chain
    /// shares it. No row, or no session id, proved nothing. A refusal ends this session
    /// only, never the person's other applications.
    /// </remarks>
    private async Task<Error?> RefuseWithoutTwoStepsAsync(
        RefreshTokenEntity storedToken,
        Auth.Domain.Entities.Application application,
        string? ipAddress,
        CancellationToken cancellationToken)
    {
        if (!application.RequireTwoFactor)
        {
            return null;
        }

        var enforce = _idpSettings.ApplicationMfaEnforcementInForce == ApplicationMfaEnforcementMode.Enforce;
        var session = enforce
            ? storedToken.SessionId is { } sessionId
                ? await _sessionRepository.GetByIdAsync(sessionId, cancellationToken)
                : null
            : await ReadSessionAsync(storedToken, cancellationToken);
        var methods = session is not null && session.UserId == storedToken.UserId
            ? session.Methods
            : AuthenticationMethods.Unknown;

        if (application.AdmitsSessionThatProved(methods))
        {
            return null;
        }

        if (!enforce)
        {
            _logger.LogInformation(
                "{EventCode}: client {ClientId} requires two-step verification; the session {SessionId} of user {UserId} would be refused at {Path}",
                AppMfaSignalCodes.WouldRequire, application.Code, storedToken.SessionId, storedToken.UserId, "refresh");
            return null;
        }

        _logger.LogWarning(
            "{EventCode}: client {ClientId} requires two-step verification; the session {SessionId} of user {UserId} never proved it and ends at {Path}. IP: {IpAddress}",
            AppMfaSignalCodes.Refused, application.Code, storedToken.SessionId, storedToken.UserId, "refresh", ipAddress);

        // Best effort, like every ending on this path: the refusal stands either way, and a
        // token left alive is refused again at its next refresh.
        try
        {
            if (storedToken.SessionId is { } endedSessionId)
            {
                // The application learns it from this refusal: it is not told again (OI-155 PR B2).
                await _credentialRevocation.TerminateSessionAsync(
                    endedSessionId, storedToken.UserId, null, TokenRevocationReasons.ApplicationMfaRequired,
                    SessionEndOrigin.ThisApplication, CancellationToken.None);
            }
            else
            {
                storedToken.Revoke(revokedBy: null, reason: TokenRevocationReasons.ApplicationMfaRequired);
                await _refreshTokenRepository.UpdateAsync(storedToken, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to end the session {SessionId} of user {UserId} refused for application {ApplicationId}'s two-step requirement",
                storedToken.SessionId, storedToken.UserId, application.Id);
        }

        return ApplicationErrors.TwoFactorRequired;
    }

    /// <summary>
    /// The token's session row, or null when the token names none, the row is
    /// missing, or reading it failed. Never an error to the client: this read only says
    /// what the session proved, and whether the session still stands is decided by the
    /// write that follows (<see cref="IRefreshTokenRepository.TryRotateAsync"/>).
    /// </summary>
    private async Task<UserSession?> ReadSessionAsync(
        RefreshTokenEntity storedToken,
        CancellationToken cancellationToken)
    {
        if (storedToken.SessionId is not { } sessionId)
        {
            return null;
        }

        try
        {
            return await _sessionRepository.GetByIdAsync(sessionId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Failed to read session {SessionId} for user {UserId}; its authentication methods are unknown for this refresh",
                sessionId, storedToken.UserId);
            return null;
        }
    }

    /// <summary>
    /// The refusal of a token whose session has ended, has no row, or is not named (OI-114): the
    /// answer of a token revoked with its session, never the theft response, since the session's end
    /// is what refused it. What is left of the session's tokens is revoked, the presented one
    /// included, whatever the ending did or did not reach. Without the request's cancellation, and a
    /// failure is a warning: the refusal stands either way, and the next refresh is refused the same way.
    /// </summary>
    private async Task<Error> RefuseEndedSessionAsync(RefreshTokenEntity storedToken, string? ipAddress)
    {
        _logger.LogInformation(
            "Refresh rejected for user {UserId}: session {SessionId} has ended or has no row. IP: {IpAddress}",
            storedToken.UserId, storedToken.SessionId, ipAddress);

        try
        {
            if (storedToken.SessionId is { } sessionId)
            {
                await _refreshTokenRepository.RevokeBySessionIdAsync(
                    sessionId, revokedBy: null, TokenRevocationReasons.SessionAlreadyEnded, CancellationToken.None);
            }
            else
            {
                storedToken.Revoke(revokedBy: null, TokenRevocationReasons.SessionAlreadyEnded);
                await _refreshTokenRepository.UpdateAsync(storedToken, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to revoke the refresh tokens left under ended session {SessionId} of user {UserId}",
                storedToken.SessionId, storedToken.UserId);
        }

        return AuthErrors.RefreshTokenRevoked;
    }

    /// <summary>
    /// Ends a sign-in whose IdP session has ended, a platform app's own or an
    /// application's: the token's session (its refresh tokens, its row, and its id
    /// on the blacklist), or the token alone when it names none. Without the
    /// request's cancellation, like the other revocations on this path; a failure is
    /// a warning, and the next refresh is refused the same way.
    /// </summary>
    private async Task EndChainOfEndedIdpSessionAsync(RefreshTokenEntity storedToken, Guid idpSessionId, string? ipAddress)
    {
        if (storedToken.ApplicationId is { } applicationId)
        {
            _logger.LogInformation(
                "Refresh rejected for user {UserId}: IdP session {IdpSessionId}, which this sign-in of application {ApplicationId} was born with, has ended. IP: {IpAddress}",
                storedToken.UserId, idpSessionId, applicationId, ipAddress);
        }
        else
        {
            _logger.LogInformation(
                "Refresh rejected for user {UserId}: IdP session {IdpSessionId}, which this platform sign-in was born with, has ended. IP: {IpAddress}",
                storedToken.UserId, idpSessionId, ipAddress);
        }

        try
        {
            if (storedToken.SessionId is { } sessionId)
            {
                // The application learns it from this refusal: it is not told again (OI-155 PR B2).
                await _credentialRevocation.TerminateSessionAsync(
                    sessionId, storedToken.UserId, null, TokenRevocationReasons.IdpSessionEnded,
                    SessionEndOrigin.ThisApplication, CancellationToken.None);
                return;
            }

            storedToken.Revoke(revokedBy: null, reason: TokenRevocationReasons.IdpSessionEnded);
            await _refreshTokenRepository.UpdateAsync(storedToken, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to end the sign-in of user {UserId} after its IdP session {IdpSessionId} ended",
                storedToken.UserId, idpSessionId);
        }
    }

    /// <summary>
    /// Records a use of the IdP session the token's chain was born from: the half
    /// of the tree model that keeps a session alive while the person works in an
    /// application (OI-155, D-155-9). Never revives one that is revoked, past its
    /// lifetime or idle (the write re-checks all three), and never refuses the
    /// refresh: the chain was checked before this, and only an accepted refresh
    /// reaches it. Best-effort, without the request's cancellation: a failure is a
    /// warning, never an error to the client.
    /// </summary>
    private async Task RecordIdpSessionUseAsync(RefreshTokenEntity storedToken)
    {
        if (storedToken.IdpSessionId is not { } idpSessionId)
        {
            return;
        }

        try
        {
            await _idpSessionReader.RecordUseAsync(idpSessionId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to record the use of IdP session {IdpSessionId} by a refresh of user {UserId}",
                idpSessionId, storedToken.UserId);
        }
    }

    /// <summary>
    /// True only when the token names a session that holds no refresh token
    /// still live (neither revoked nor expired). No session, or a read that
    /// failed, answers false, so the caller falls back to treating the token as
    /// theft: the safe side.
    /// </summary>
    private async Task<bool> IsFamilyDeadAsync(
        RefreshTokenEntity token,
        CancellationToken cancellationToken)
    {
        if (token.SessionId is not { } sessionId)
        {
            return false;
        }

        try
        {
            return !await _refreshTokenRepository.HasLiveTokenInSessionAsync(sessionId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Failed to read the refresh tokens of session {SessionId} for user {UserId}; the replayed token is treated as reuse",
                sessionId, token.UserId);
            return false;
        }
    }

    /// <summary>
    /// What the session proved and when it started, for a platform token. A token
    /// with no live session row behind it proved nothing anyone can read back:
    /// <see cref="AuthenticationMethods.Unknown"/>, which emits no amr or auth_time
    /// and, for a platform administrator under enforcement, asks for a new sign-in.
    /// </summary>
    private (AuthenticationMethods Methods, DateTimeOffset? StartedAt) SessionAuthentication(
        RefreshTokenEntity storedToken,
        UserSession? session)
    {
        if (storedToken.ApplicationId is not null)
        {
            return (AuthenticationMethods.Unknown, null);
        }

        if (session is not { IsActive: true } || session.UserId != storedToken.UserId)
        {
            _logger.LogWarning(
                "No live session row {SessionId} behind the refresh of user {UserId}; its authentication methods are unknown",
                storedToken.SessionId, storedToken.UserId);
            return (AuthenticationMethods.Unknown, null);
        }

        var methods = session.Methods;

        // Dapper hands DATETIME2 back with no Kind; the column holds UTC.
        return methods.IsUnknown
            ? (methods, null)
            : (methods, new DateTimeOffset(DateTime.SpecifyKind(session.CreatedAt, DateTimeKind.Utc)));
    }

    /// <summary>
    /// Whether <paramref name="clientId"/> names the application
    /// <paramref name="token"/> was issued to, and that application is active. The
    /// identifiers are compared, never the strings, as the code exchange does. A
    /// first-party token belongs to no client, so no client_id names it.
    /// </summary>
    private async Task<bool> IsIssuedToClientAsync(
        RefreshTokenEntity token,
        string clientId,
        CancellationToken cancellationToken)
    {
        if (token.ApplicationId is not { } applicationId)
        {
            return false;
        }

        var application = await _applicationRepository.GetByCodeAsync(clientId, cancellationToken);
        return application is { IsActive: true } && application.Id == applicationId;
    }

    /// <summary>
    /// Authenticates a refresh request that carries a client assertion: only an application's
    /// token can be, with a sign-in key of that same application. A first-party token belongs
    /// to no client, so an assertion with it is refused before any key is read.
    /// </summary>
    private async Task<ErrorOr<Success>> AuthenticateForTokenAsync(
        RefreshTokenEntity token,
        ClientAssertionRequest assertion,
        CancellationToken cancellationToken)
    {
        if (token.ApplicationId is not { } applicationId)
        {
            _logger.LogWarning(
                "First-party refresh token of user {UserId} presented with a client assertion. IP: {IpAddress}",
                token.UserId, assertion.IpAddress);
            return AuthErrors.InvalidClient;
        }

        var authenticated = await _clientAuthenticator.AuthenticateAsync(
            assertion, MachineKeyPurpose.SignIn, cancellationToken);
        if (authenticated.IsError)
        {
            return authenticated.Errors;
        }

        if (authenticated.Value.ApplicationId != applicationId)
        {
            _logger.LogWarning(
                "Refresh token of application {ApplicationId} presented with a key of application {KeyApplicationId}. IP: {IpAddress}",
                applicationId, authenticated.Value.ApplicationId, assertion.IpAddress);
            return AuthErrors.InvalidClient;
        }

        return Result.Success;
    }

    /// <summary>
    /// The live replacement of a just-rotated token, when the presentation may be
    /// the same client whose rotation response was lost; <c>null</c> otherwise.
    /// <para>
    /// Two kinds of presentation qualify, each with its own window:
    /// a first-party token from the first-party cookie (no script can read it, so a
    /// second holder needs the browser's files, not an XSS), within
    /// <c>Jwt:RefreshReplayGraceSeconds</c>; and an application's token sent by that
    /// same application, named by its client_id, within
    /// <c>Jwt:ApplicationRefreshReplayGraceSeconds</c> (0 turns it off). Either only
    /// while rotation is on, and only while the replacement is still live. Anything
    /// else falls through to the reuse detection exactly as before.
    /// </para>
    /// </summary>
    private async Task<RefreshTokenEntity?> FindReplayGraceReplacementAsync(
        RefreshTokenCommand request,
        RefreshTokenEntity presented,
        bool clientConfirmed,
        bool clientAuthenticated,
        CancellationToken cancellationToken)
    {
        if (!_jwtSettings.RotateRefreshTokens ||
            ReplayGraceWindow(request, presented, clientConfirmed) is not { } grace ||
            !presented.IsWithinReplayGrace(grace, DateTime.UtcNow))
        {
            return null;
        }

        // A bound replacement is never handed to a request that did not authenticate (OI-171):
        // the rotation that bound the chain proved the key, and a grace answer must not let an
        // unauthenticated holder of the token before it mint from a bound chain.
        return await FindLiveReplacementAsync(presented, cancellationToken) is { } replacement &&
               (clientAuthenticated || !replacement.RequiresClientAuthentication)
            ? replacement
            : null;
    }

    /// <summary>
    /// The token a spent one was replaced with, while it is still live; <c>null</c> otherwise.
    /// </summary>
    private async Task<RefreshTokenEntity?> FindLiveReplacementAsync(
        RefreshTokenEntity spent,
        CancellationToken cancellationToken)
    {
        // The replacement as STORED, never re-derived: it may sit under another key than
        // the presented token's (a rotation in between), and only the stored value is sure.
        var replacement = await _refreshTokenRepository.GetByStoredTokenHashAsync(
            spent.ReplacementTokenHash!, cancellationToken);

        return replacement is { IsRevoked: false } &&
               !replacement.IsExpired() &&
               replacement.UserId == spent.UserId
            ? replacement
            : null;
    }

    /// <summary>
    /// What <paramref name="renewal"/> was already answered with when it spent <paramref name="spent"/>
    /// (S14): the stored row, and the token itself. <c>null</c> when another renewal spent it, or when the
    /// answer has been used or has ended since; the request is then judged like any other.
    /// </summary>
    private async Task<(RefreshTokenEntity Stored, string Token)?> FindEarlierAnswerAsync(
        NamedRenewal? renewal,
        RefreshTokenEntity spent,
        CancellationToken cancellationToken) =>
        renewal?.TokenGivenFor(spent) is { } token &&
        await FindLiveReplacementAsync(spent, cancellationToken) is { } stored
            ? (stored, token)
            : null;

    /// <summary>
    /// The grace window this presentation may be answered in, or null for none. A
    /// first-party token never gets the application window, and an application's
    /// token never gets the cookie window.
    /// </summary>
    private TimeSpan? ReplayGraceWindow(
        RefreshTokenCommand request,
        RefreshTokenEntity presented,
        bool clientConfirmed)
    {
        // Only first-party sessions (no application) are ever delivered as the
        // cookie. The channel is what the request claims, and a non-browser client
        // can claim it; an application's token presented "from the cookie" is
        // therefore not given the window its holder could never have needed.
        if (presented.ApplicationId is null)
        {
            return request.ReplayGraceEligible ? _jwtSettings.RefreshReplayGrace : null;
        }

        // An application's token, only when the request names that application
        // (RFC 6749 §6). The client_id of a public client is no secret, so this
        // stops another application, not a thief of this one; the window and the
        // single use are what bound that thief.
        return clientConfirmed && _jwtSettings.ApplicationRefreshReplayGrace > TimeSpan.Zero
            ? _jwtSettings.ApplicationRefreshReplayGrace
            : null;
    }

    /// <summary>
    /// Decides what a request that lost the rotation race gets. <c>null</c> means
    /// "succeed": the request is answered with a sibling token.
    /// <list type="bullet">
    /// <item>A grace answer that lost: the replacement was spent by someone else in
    /// the meantime, so two parties hold this chain. Reuse detection, as today.</item>
    /// <item>The token was ended in bulk while this request was in flight (a sign-out,
    /// a lockout): the session is over. Minting a sibling here would outlive it.</item>
    /// <item>A normal rotation that lost to a grace answer: the winner retried the
    /// previous token while this request presented the current one, so two parties
    /// hold this chain. Reuse detection, as when a grace answer loses.</item>
    /// <item>A request without the key that lost to a rotation which bound the chain (OI-171):
    /// the winner proved the application's key, this request did not. It is refused as
    /// <c>Auth.InvalidClient</c> with nothing created and nothing revoked, as a bound token
    /// presented without the key is: a sibling minted here would be an unbound token out of a
    /// bound chain.</item>
    /// <item>Otherwise another request of the same holder rotated it a moment
    /// earlier — concurrency, not theft. It is answered as it always was: with a
    /// token of its own in the same session, and nothing revoked. The session must
    /// still be live when that token is written (OI-114); one that ended since is
    /// refused.</item>
    /// </list>
    /// </summary>
    private async Task<Error?> ResolveLostRotationAsync(
        RefreshTokenEntity lost,
        RefreshTokenEntity sibling,
        bool answeredFromGrace,
        bool clientAuthenticated,
        string? ipAddress,
        CancellationToken cancellationToken)
    {
        // The lost token as the winner left it, read once for every question below.
        var current = await _refreshTokenRepository.GetByIdAsync(lost.Id, cancellationToken);

        if (await SessionEndedInFlightAsync(current, cancellationToken))
        {
            _logger.LogInformation(
                "Refresh for user {UserId} lost its rotation to a session end that happened in flight. IP: {IpAddress}",
                lost.UserId, ipAddress);
            return AuthErrors.RefreshTokenRevoked;
        }

        if (!clientAuthenticated && await WinnerBoundTheChainAsync(current, cancellationToken))
        {
            _logger.LogWarning(
                "Refresh for user {UserId} lost its rotation to a request that bound the chain to the application's key, and was presented without it; nothing is issued. IP: {IpAddress}",
                lost.UserId, ipAddress);
            return AuthErrors.InvalidClient;
        }

        if (answeredFromGrace || (current is not null && WasSpentByGraceAnswer(current)))
        {
            return await RevokeForReuseAsync(lost.UserId, ipAddress);
        }

        if (!await _refreshTokenRepository.TryCreateSiblingAsync(sibling, cancellationToken))
        {
            return await RefuseEndedSessionAsync(lost, ipAddress);
        }

        _logger.LogWarning(
            "RefreshToken.ConcurrentRotation: two refreshes of one token raced for user {UserId}, session {SessionId}; the later one was answered with a sibling token. IP: {IpAddress}",
            lost.UserId, lost.SessionId, ipAddress);

        return null;
    }

    /// <summary>
    /// Whether the session of a token that just lost its rotation was ended while
    /// the request was in flight. The lost token itself is no evidence: the winner
    /// rotated it, and a sign-out or lockout that came after revokes only what was
    /// still live — the winner's replacement. So the replacement is followed too.
    /// A lost token or a replacement that cannot be found counts as ended: the safe
    /// side is to mint nothing.
    /// </summary>
    /// <param name="current">The lost token re-read after the rotation was lost.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    private async Task<bool> SessionEndedInFlightAsync(
        RefreshTokenEntity? current,
        CancellationToken cancellationToken)
    {
        if (current is null || current.WasTerminatedInBulk)
        {
            return true;
        }

        if (string.IsNullOrEmpty(current.ReplacedByTokenHash))
        {
            return false;
        }

        var replacement = await _refreshTokenRepository.GetByStoredTokenHashAsync(
            current.ReplacementTokenHash!, cancellationToken);
        return replacement is null || replacement.WasTerminatedInBulk;
    }

    /// <summary>
    /// Whether the rotation that beat this request left a replacement bound to the application's
    /// key (OI-171). False when the lost token names no replacement or it cannot be found.
    /// </summary>
    private async Task<bool> WinnerBoundTheChainAsync(
        RefreshTokenEntity? current,
        CancellationToken cancellationToken)
    {
        if (current is null || string.IsNullOrEmpty(current.ReplacedByTokenHash))
        {
            return false;
        }

        var replacement = await _refreshTokenRepository.GetByStoredTokenHashAsync(
            current.ReplacementTokenHash!, cancellationToken);
        return replacement is { RequiresClientAuthentication: true };
    }

    /// <summary>
    /// Whether a grace answer spent this token: rotated, with no successor named.
    /// Only a grace answer writes that; every other rotation names its replacement.
    /// </summary>
    private static bool WasSpentByGraceAnswer(RefreshTokenEntity token) =>
        string.Equals(token.ReasonRevoked, TokenRevocationReasons.Rotated, StringComparison.Ordinal)
        && string.IsNullOrEmpty(token.ReplacedByTokenHash);

    /// <summary>
    /// A rotated token presented a second time: two parties hold it. Every
    /// credential of the user is revoked and the owner is told, once per incident.
    /// </summary>
    /// <remarks>
    /// None of it runs on the request's cancellation. The count is the first
    /// write and it spends the incident's one notice: a count committed and then
    /// abandoned, or a wipe or a notice cut short because the client went away,
    /// would never run again for this incident, and going away is what a thief
    /// would choose.
    /// </remarks>
    private async Task<Error> RevokeForReuseAsync(Guid userId, string? ipAddress)
    {
        _logger.LogWarning(
            "Attempted reuse of revoked refresh token for user {UserId}. Revoking all tokens. IP: {IpAddress}",
            userId, ipAddress);

        // Counted here, before the wipe below sweeps the same rows again: this
        // count is what limits the owner's notice to one per incident. The stored
        // procedure behind it also ends every session row of the user.
        var revoked = await _refreshTokenRepository.RevokeAllForUserAsync(
            userId,
            null, // revokedBy - system action
            TokenRevocationReasons.RefreshTokenReuse,
            CancellationToken.None);

        await RevokeRemainingCredentialsAsync(userId);

        // Only this call learns which sessions ended: the wipe above finds their rows already
        // ended. Every application holding one is told (OI-155 PR B2, D-B2-5 (a)), the one whose
        // token came back too, since either holder may be the thief. Never throws.
        await _credentialRevocation.NotifySessionsEndedAsync(
            userId, revoked.Sessions, SessionEndOrigin.Elsewhere, triggeredBy: null);

        await NotifyReuseDetectedAsync(userId, revoked.LiveTokenCount, ipAddress, CancellationToken.None);

        return AuthErrors.TokenRevoked;
    }

    /// <summary>
    /// The rest of the lock-out every compromise path makes: every access token
    /// issued before now is refused through the user-wide blacklist entry (held
    /// one hour, X04), and the sign-in page's SSO sessions are revoked. The
    /// session rows themselves were already ended by the count's stored
    /// procedure, so no session id is blacklisted here: the user-wide entry is
    /// what stops the access tokens already out. Revoking the refresh tokens
    /// alone left those working until they expired, and the SSO cookie able to
    /// mint new ones.
    ///
    /// Nothing here may propagate. The refresh tokens are already revoked, so
    /// neither holder can renew; turning this 403 into a 500 would hide that
    /// from the legitimate client and change nothing for the thief. The failure
    /// is logged for an operator to finish by hand. It runs without the
    /// request's cancellation (see the caller), so a cancellation surfacing here
    /// is a timeout, and a failure like any other.
    /// </summary>
    private async Task RevokeRemainingCredentialsAsync(Guid userId)
    {
        try
        {
            await _credentialRevocation.RevokeAllCredentialsAsync(
                userId,
                revokedBy: null, // a system reaction, not an administrator acting now
                TokenRevocationReasons.RefreshTokenReuse,
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Refresh-token reuse for user {UserId}: the refresh tokens are revoked, but ending the sessions, access tokens and SSO sessions failed",
                userId);
        }
    }

    /// <summary>
    /// Tells the account owner that every one of their sessions was revoked -
    /// but only when the revocation actually took a live session away.
    ///
    /// One incident produces many detections. The mass revocation kills the
    /// tokens held by every other tab and device, and each of those reports
    /// reuse in turn on its next refresh, so the warning can appear dozens of
    /// times for a single event. Only the first of them finds anything live to
    /// revoke; gating on the count therefore yields exactly one notice per
    /// incident, with no timer and no rate-limit table to keep correct.
    ///
    /// Nothing here may propagate. The revocation has already committed, and
    /// turning a clean 403 into a 500 because an email could not be raised
    /// would be strictly worse for the caller.
    /// </summary>
    private async Task NotifyReuseDetectedAsync(
        Guid userId,
        int revokedCount,
        string? ipAddress,
        CancellationToken cancellationToken)
    {
        if (revokedCount <= 0)
        {
            return;
        }

        try
        {
            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);

            // A hard-deleted account can still have a lingering revoked token
            // pointed at it. There is then no address left to write to, and no
            // owner left to warn.
            if (user is null)
            {
                return;
            }

            await _publisher.Publish(
                new RefreshTokenReuseDetectedEvent(
                    user.Id,
                    user.Email,
                    user.NameToShow,
                    ipAddress,
                    DateTime.UtcNow),
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to raise the refresh-token reuse notice for user {UserId}", userId);
        }
    }
}
