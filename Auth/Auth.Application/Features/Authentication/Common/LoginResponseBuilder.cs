using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Auth.Domain.Enums;
using RefreshTokenEntity = Auth.Domain.Entities.RefreshToken;

namespace Auth.Application.Features.Authentication.Common;

/// <summary>
/// Shared service that builds a LoginResponse with JWT tokens and user info.
/// Used by both LoginCommandHandler and ExternalLoginCommandHandler to avoid
/// duplicating the token generation + response building logic.
/// </summary>
public class LoginResponseBuilder : ILoginResponseBuilder
{
    private readonly ITokenClaimsResolver _tokenClaimsResolver;
    private readonly IPlatformMfaPolicy _platformMfaPolicy;
    private readonly IJwtTokenService _jwtTokenService;
    private readonly ICredentialHasher _credentialHasher;
    private readonly IAccountLockout _accountLockout;
    private readonly ILoginAttemptRepository _loginAttemptRepository;
    private readonly IUserSessionRepository _sessionRepository;
    private readonly IIdpSessionRepository _idpSessionRepository;
    private readonly IUserKnownDeviceRepository _knownDeviceRepository;
    private readonly IGeoIpLookup _geoIpLookup;
    private readonly ICredentialRevocationService _credentialRevocation;
    private readonly IPublisher _publisher;
    private readonly JwtSettings _jwtSettings;
    private readonly IdentityProviderSettings _idpSettings;
    private readonly NotificationSettings _notificationSettings;
    private readonly SessionSettings _sessionSettings;
    private readonly TimeProvider _timeProvider;
    private readonly IBrowserSignInContext _browserSignIn;
    private readonly IRequestClientAddress _requestClientAddress;
    private readonly ILogger<LoginResponseBuilder> _logger;

    /// <summary>
    /// Recorded on sessions ended to stay within the concurrent session limit.
    /// Documented alongside the other EndReason writers in UserSessions.sql.
    /// </summary>
    private const string SessionLimitEndReason = "session_limit";

    public LoginResponseBuilder(
        ITokenClaimsResolver tokenClaimsResolver,
        IPlatformMfaPolicy platformMfaPolicy,
        IJwtTokenService jwtTokenService,
        ICredentialHasher credentialHasher,
        IAccountLockout accountLockout,
        ILoginAttemptRepository loginAttemptRepository,
        IUserSessionRepository sessionRepository,
        IIdpSessionRepository idpSessionRepository,
        IUserKnownDeviceRepository knownDeviceRepository,
        IGeoIpLookup geoIpLookup,
        ICredentialRevocationService credentialRevocation,
        IPublisher publisher,
        IOptionsSnapshot<JwtSettings> jwtSettings,
        IOptionsSnapshot<IdentityProviderSettings> idpSettings,
        IOptionsSnapshot<NotificationSettings> notificationSettings,
        IOptionsSnapshot<SessionSettings> sessionSettings,
        TimeProvider timeProvider,
        IBrowserSignInContext browserSignIn,
        IRequestClientAddress requestClientAddress,
        ILogger<LoginResponseBuilder> logger)
    {
        _tokenClaimsResolver = tokenClaimsResolver;
        _platformMfaPolicy = platformMfaPolicy;
        _jwtTokenService = jwtTokenService;
        _credentialHasher = credentialHasher;
        _accountLockout = accountLockout;
        _loginAttemptRepository = loginAttemptRepository;
        _sessionRepository = sessionRepository;
        _idpSessionRepository = idpSessionRepository;
        _knownDeviceRepository = knownDeviceRepository;
        _geoIpLookup = geoIpLookup;
        _credentialRevocation = credentialRevocation;
        _publisher = publisher;
        _jwtSettings = jwtSettings.Value;
        _idpSettings = idpSettings.Value;
        _notificationSettings = notificationSettings.Value;
        _sessionSettings = sessionSettings.Value;
        _timeProvider = timeProvider;
        _browserSignIn = browserSignIn;
        _requestClientAddress = requestClientAddress;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<ErrorOr<LoginResponse>> BuildAsync(
        User user,
        string? ipAddress,
        string? userAgent,
        string? deviceId,
        AuthenticationMethods authenticationMethods,
        bool passwordProven,
        CancellationToken cancellationToken,
        bool establishIdpSession = true,
        string? audience = null,
        Guid? applicationId = null,
        string? scope = null,
        Guid? twoFactorChallengeId = null,
        bool persistent = false,
        Guid? linkedIdpSessionId = null,
        bool requiresClientAuthentication = false,
        SignInDevice? device = null,
        Guid? heldAttemptId = null,
        TimeSpan? signInLifetime = null)
    {
        // An account whose password an administrator chose gets no session before the person has
        // replaced it, whichever way they signed in (OI-318): every platform sign-in comes through
        // here, and this comes before anything is counted or written. An application's code exchange
        // is not held: it renews a sign-in that already has its session.
        if (applicationId is null && user.OwesNewPassword)
        {
            return await HoldForNewPasswordAsync(
                user, ipAddress, userAgent, authenticationMethods, persistent, twoFactorChallengeId, heldAttemptId, cancellationToken);
        }

        // The one place the administrator's StaySignedInMode applies (OI-165):
        // every exit that mints a session comes through here. Read only now, at
        // minting, so a change of the setting touches no existing session.
        var persistentInForce = _idpSettings.SignInIsPersistent(persistent);

        // The refusal branch of the concurrent session limit, and the first thing
        // this method does. Once past here a refresh token row exists and an
        // access token has been signed; refusing after that would hand out
        // credentials for a sign-in that was rejected.
        var limit = _sessionSettings.MaxConcurrentSessions;
        if (limit > 0 && !_sessionSettings.TerminateOldestOnMax)
        {
            var pressure = await _sessionRepository.GetActiveSessionPressureAsync(
                user.Id, cancellationToken);
            var activeCount = pressure.Count;

            if (activeCount >= limit)
            {
                // Without this the user opens their own sign-in history and finds
                // nothing where their rejected attempt should be. The reason is
                // written as prose because FailureReason holds text a person
                // reads, not a code. After a two-factor ceremony the refusal
                // settles the row that ceremony already opened — appending here
                // would leave one sign-in showing as both pending and refused.
                await RecordOutcomeAsync(
                    user, ipAddress, userAgent, applicationId, twoFactorChallengeId, heldAttemptId,
                    succeeded: false,
                    failureReason: "Maximum concurrent sessions reached",
                    cancellationToken);

                _logger.LogInformation(
                    "Refused sign-in for user {UserId}: {ActiveCount} active sessions at a limit of {Limit}, earliest expiry {EarliestExpiry}",
                    user.Id, activeCount, limit, pressure.EarliestExpiry);

                return SessionErrors.MaxSessionsReached(
                    activeCount, limit, pressure.EarliestExpiry);
            }
        }

        // Roles, permissions and org-scoped claims, all narrowed to the
        // application this token is for. A platform login (applicationId null)
        // gets the user's full authority, exactly as before; an application
        // token gets only that application's — so a role granted for one app can
        // no longer be enforced by another that never issued it.
        var resolved = await _tokenClaimsResolver.ResolveAsync(user.Id, applicationId, cancellationToken);

        // A platform administrator whose session has not proved a second factor
        // gets no platform authority while TwoFactor:EnforceForPlatformAdmins is
        // on. The same decision the refresh makes, from the same service.
        var mfa = await _platformMfaPolicy.EvaluateAsync(
            user.Id, applicationId, resolved, authenticationMethods, cancellationToken);
        var claims = mfa.Claims;
        var roleNames = claims.RoleCodes;
        var permissions = claims.Permissions;
        var organizationPermissions = claims.OrganizationPermissions;

        // Read once, before the mint: the session's start and the token's
        // auth_time are the same instant, so a refresh that reads the start back
        // reproduces exactly the auth_time this token carries.
        var now = _timeProvider.GetUtcNow();

        // A stable session id, constant across access-token refreshes, ties the
        // session row and all of its refresh tokens together (carried as "sid").
        var sessionId = Guid.NewGuid();

        // Parsed once, here, and handed to both the session row and the device
        // ledger below. Two parses would be two chances to disagree, and the two
        // consumers are the session list the user reads and the security email
        // they receive — "Chrome on Windows" in one and "Edge" in the other reads
        // as a second, unexplained sign-in.
        var parsedAgent = UserAgentParser.Parse(userAgent);
        var deviceName = parsedAgent.Describe();

        // The browser the ledger and the notice tell this sign-in apart by: the
        // request's own, unless the caller names another (OI-305, D-305-1 (b)). A
        // public client's code exchange without an identifier is named by the browser
        // that signed in and asked for the code, whatever runs the application. The
        // session row's signature follows it, because that signature is the key that
        // files the session under its device (UserSessions.DeviceHash): the device
        // list and "forget this device" reach the session through it. The session's
        // address, agent, identifier and label stay the request's.
        var deviceAgent = device is null ? parsedAgent : UserAgentParser.Parse(device.Value.UserAgent);
        var signatureId = device is null ? deviceId : device.Value.DeviceId;
        var deviceLabel = device is null ? deviceName : deviceAgent.Describe();
        var deviceHash = UserKnownDevice.ComputeHash(signatureId, deviceAgent.Browser, deviceAgent.Os);

        // What this browser's signature would have been before the client sent
        // its identifier on every request. Accounts created while verify-email
        // omitted it hold a row under exactly this value, and the ledger would
        // otherwise record the same browser a second time — with a "new device"
        // email announcing it. Only rows first seen before the header shipped are
        // adopted (OI-305, rule 3). Null when there is nothing to reconcile: no id
        // was sent, so the current signature already IS the legacy one.
        var legacySignature = string.IsNullOrWhiteSpace(signatureId)
            ? null
            : UserKnownDevice.ComputeHash(null, deviceAgent.Browser, deviceAgent.Os);

        // amr and auth_time for platform tokens only. An application's access token
        // never carries them (S23, AM10, D-T5 A): it stays the same across refreshes,
        // which cannot re-prove anything. The methods the exchange passes are still
        // recorded on the session row below, where the refresh reads them (AM6).
        var authentication = applicationId is null
            ? new AccessTokenAuthentication(authenticationMethods, now, mfa.Requirement)
            : AccessTokenAuthentication.Unrecorded;

        // Generate tokens
        var accessToken = _jwtTokenService.GenerateAccessToken(
            user, permissions, roleNames, authentication, sessionId, organizationPermissions, audience, scope, claims.Organization);
        var jwtId = _jwtTokenService.GetTokenId(accessToken) ?? Guid.NewGuid().ToString();
        var refreshToken = _jwtTokenService.GenerateRefreshToken();
        var refreshTokenHash = _credentialHasher.Hash(CredentialPurpose.RefreshToken, refreshToken);

        // The caller is asked for once, right before the first row written here (OI-341):
        // one who has left by now leaves no session and no token behind. From that row on
        // the sign-in is saved and recorded whole, whoever waits for its answer, so the
        // token is replaced instead of passed on, and a step added below finishes too.
        cancellationToken.ThrowIfCancellationRequested();
        cancellationToken = CancellationToken.None;

        // Mint the IdP SSO session (the cookie's server-side counterpart) so a
        // later authorize request can recognize the browser. Without "Stay signed
        // in" (as StaySignedInMode resolves it) it is a browser session: shorter,
        // and it idles out (OI-154). Minted
        // BEFORE the refresh token, so the token names it only when it exists: the
        // platform app's own refreshes count as its use (D-154-2 (b)) and stop with
        // it (D-74-1 (c)), and a link naming no row means a purged session, never a
        // failed minting. Minting must never break the sign-in itself: a failure
        // leaves the token unlinked.
        var minted = establishIdpSession
            ? await MintIdpSessionAsync(user, persistentInForce, now.UtcDateTime, ipAddress, userAgent, deviceId, authenticationMethods, cancellationToken)
            : null;

        // Only a browser's sign-in is tied to the session it minted (D-74-3 (a)). A
        // server, the SDK or a script sends no Origin: its token stays unlinked and
        // refreshes as it always did. Decided here and stored as the link, so a
        // refresh cookie copied out of the browser and replayed without an Origin
        // is still refused once the session ends.
        // A sign-in with a lifetime of its own is tied to itself instead, and to no
        // browser (ADR 0010, RefreshToken.HasFixedEnd).
        var idpSessionId = establishIdpSession
            ? (_browserSignIn.IsBrowserSignIn ? minted?.Id : null)
            : signInLifetime is null ? linkedIdpSessionId : sessionId;
        var idpSessionToken = minted?.Token;

        var refreshLifetime = signInLifetime ?? _jwtSettings.RefreshTokenLifetime;

        // The first refresh token (only its hash is stored, not the plain token). The
        // ApplicationId scopes the token to the requesting app so refreshes
        // re-mint the same per-app audience, and the scope is the grant a
        // refresh narrows and never widens.
        var refreshTokenEntity = RefreshTokenEntity.Create(
            user.Id,
            refreshTokenHash,
            jwtId,
            applicationId,
            refreshLifetime,
            ipAddress,
            userAgent,
            sessionId,
            scope,
            idpSessionId,
            requiresClientAuthentication);

        // The session row, under the user's active sessions. Its Id equals the access
        // token's "sid" claim, so it stays the current session across refreshes, and it
        // decides whether they are answered (OI-114).
        var startedAt = now.UtcDateTime;
        var session = new UserSession(
            sessionId,
            user.Id,
            applicationId,                               // which app this sign-in belongs to
            refreshTokenEntity.Id,                       // refreshTokenId
            refreshTokenHash,                            // sessionTokenHash
            ipAddress ?? "unknown",                      // IpAddress is NOT NULL
            userAgent,
            parsedAgent.DeviceType,
            deviceId,
            deviceName,
            deviceHash,
            _geoIpLookup.Resolve(ipAddress),
            startedAt,                                         // createdAt (StartedAt = auth_time)
            startedAt.Add(refreshLifetime),                    // expiresAt
            startedAt,                                         // lastActivityAt
            true,                                              // isActive
            null,                                              // terminatedAt
            null,                                              // terminationReason
            authenticationMethods);                            // what this sign-in proved

        // The session and its token are written together, after one more look at the account
        // (OI-114): the password this sign-in proved may have been replaced since it was read,
        // or the account deactivated or locked by an administrator. Refused or failed, nothing
        // of the sign-in stays: neither of the two rows, nor the session minted above, whose
        // cookie nobody has received.
        var premise = SignInPremise.Of(passwordProven, user.PasswordChangedAt);
        var started = false;
        try
        {
            var admitted = await _sessionRepository.CreateWithFirstTokenAsync(
                session, refreshTokenEntity, premise, CancellationToken.None);
            if (admitted.IsError)
            {
                // In the account's own history like any refused attempt, and never counted on its
                // lock. After a two-factor ceremony it settles the row that ceremony opened.
                await RecordOutcomeAsync(
                    user, ipAddress, userAgent, applicationId, twoFactorChallengeId, heldAttemptId,
                    succeeded: false,
                    failureReason: premise.FailureReason(admitted.FirstError),
                    cancellationToken);

                _logger.LogWarning(
                    "Refused sign-in for user {UserId}: the account changed after the sign-in was proven ({Reason})",
                    user.Id, admitted.FirstError.Code);

                return admitted.Errors;
            }

            started = true;
        }
        finally
        {
            if (!started && minted is { } unused)
            {
                await EndUnusedIdpSessionAsync(unused.Id, user.Id);
            }
        }

        // The eviction branch of the limit. Running after the insert is what
        // guarantees the sign-in happening right now is the most recently used
        // session and therefore always survives.
        //
        // Failure here is logged and swallowed: the user is authenticated and the
        // session is saved, and TerminateBeyondLimitAsync ends everything past the
        // limit rather than one row, so the next sign-in corrects it.
        if (limit > 0 && _sessionSettings.TerminateOldestOnMax)
        {
            try
            {
                var evicted = await _credentialRevocation.EnforceConcurrentSessionLimitAsync(
                    user.Id, limit, SessionLimitEndReason, cancellationToken);

                if (evicted.Count > 0)
                {
                    await _publisher.Publish(
                        new SessionLimitEnforcedEvent(
                            user.Id,
                            user.Email,
                            user.NameToShow,
                            [.. evicted.Select(s => new EndedSession(
                                s.Id, s.DeviceName, s.IpAddress, s.LastActivityAt))],
                            deviceName,
                            limit,
                            DateTime.UtcNow),
                        cancellationToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to enforce the concurrent session limit for user {UserId}", user.Id);
            }
        }

        // Record successful login. Only a sign-in that proved the password lifts an
        // automatic lock and starts a new count; any other writes the last-login
        // fields alone (owner decision G8). The same statement reports the last
        // sign-in it replaced: the account's own history, which the new-device
        // notice below is decided from.
        var prior = await _accountLockout.RecordSignInAsync(user.Id, ipAddress, passwordProven, cancellationToken);

        // The agent is recorded so the user's own sign-in history can name the
        // client. It used to be dropped here, which left every successful entry
        // in that history describing nothing. Its id is this sign-in's own row, which
        // the comparison below must never count as the account's history.
        var currentAttemptId = await RecordOutcomeAsync(
            user, ipAddress, userAgent, applicationId, twoFactorChallengeId, heldAttemptId,
            succeeded: true,
            failureReason: null,
            cancellationToken);

        _logger.LogInformation("User {UserId} logged in successfully from {IpAddress}",
            user.Id, ipAddress);

        // The device, once the sign-in is recorded (S25, AD3): the ledger says where
        // the account has signed in, so it is written after the sign-in's own rows,
        // and a ledger fault never fails a sign-in that already succeeded. Every
        // caller reaches here, the code exchange included: since OI-178 an
        // application's sign-in records the person's browser, so a sign-in cookie
        // replayed from a browser of another family or system to enter an
        // application raises this notice; one replayed with the owner's own
        // browser and system in its user agent does not (D-S25-2 (a), the owner's
        // decision of 2026-12-06). The sign-in's own instant (auth_time, read once)
        // is the alert stamp, the floor's clock and the notice's; the ledger row's
        // FirstSeenAt and LastSeenAt keep the entity's own reading of the clock.
        // Whether this is a platform sign-in is the caller's own answer (OI-305, rule 2):
        // the application id it passed, never re-derived from the request.
        var sighting = await TrackDeviceAsync(
            user, deviceHash, legacySignature, deviceLabel, platformSignIn: applicationId is null,
            prior, now.UtcDateTime, cancellationToken);

        if (applicationId is null)
        {
            // The comparison with the account's history (S25, AD1, AD10): a platform sign-in
            // only, whatever the caller does with the IdP session. Last, once every row is
            // written, so nothing the comparison does can delay or undo them. Its handler
            // also decides this sign-in's notice, once (AD7): the new-device email when it
            // is due, or under Risk:Mode = Notify the unusual-sign-in email in its place.
            // Only when the hand-over itself fails (a fault in dispatch, before anything was
            // decided) does the new-device notice go from here, so no mode ever sends less.
            var handedOver = await PublishSignInSucceededAsync(
                user, ipAddress, sighting, deviceLabel, prior, currentAttemptId, sessionId, now);

            if (!handedOver && sighting.AlertEligible)
            {
                await PublishNewDeviceNoticeAsync(user, deviceLabel, ipAddress, now.UtcDateTime);
            }
        }
        else if (sighting.AlertEligible)
        {
            // The code exchange is an application's sign-in and is never compared; it keeps
            // its device step and its notice here (D-S25-2 (a)).
            await PublishNewDeviceNoticeAsync(user, deviceLabel, ipAddress, now.UtcDateTime);
        }

        // Build response
        var tokenResponse = new TokenResponse
        {
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            ExpiresIn = (int)_jwtSettings.AccessTokenLifetime.TotalSeconds,
            RefreshExpiresIn = (int)refreshLifetime.TotalSeconds,
            Scope = scope
        };

        var userInfo = new UserInfo
        {
            Id = user.Id,
            Email = user.Email,
            FirstName = user.FirstName,
            LastName = user.LastName,
            DisplayName = user.DisplayName,
            PreferredLanguage = user.PreferredLanguage,
            TimeZone = user.TimeZone,
            Theme = user.Theme,
            Roles = roleNames,
            Permissions = permissions.ToList(),
            MfaRequirement = mfa.Requirement.ToClaimValue()
        };

        return new LoginResponse
        {
            Token = tokenResponse,
            User = userInfo,
            // Tokens are only issued once 2FA is satisfied (or not enabled),
            // so a built response never requires further verification.
            RequiresTwoFactor = false,
            IdpSessionToken = idpSessionToken,
            IdpSessionId = minted?.Id,
            // The rate-limit identity of the session just minted, written beside its cookie (OI-326 PR D).
            RateLimitIdentity = minted is { } mintedSession
                ? RateLimitIdentityGrant.For(_jwtTokenService, _logger, user.Id, mintedSession.ExpiresAt, persistentInForce)
                : null,
            // Only a session actually minted can make the cookies outlive the
            // browser; a failed minting is a browser session.
            IdpSessionIsPersistent = persistentInForce && idpSessionToken is not null,
            SessionId = sessionId
        };
    }

    /// <summary>
    /// The answer to a sign-in that proved everything asked of it, on an account that owes a new password:
    /// the ticket that lets the person choose one and completes this sign-in, and one line in their history.
    /// Nobody is signed in, so what the caller left pending on the account to say so is dropped.
    /// </summary>
    private async Task<LoginResponse> HoldForNewPasswordAsync(
        User user,
        string? ipAddress,
        string? userAgent,
        AuthenticationMethods authenticationMethods,
        bool persistent,
        Guid? twoFactorChallengeId,
        Guid? heldAttemptId,
        CancellationToken cancellationToken)
    {
        var attemptId = await RecordOutcomeAsync(
            user, ipAddress, userAgent, applicationId: null, twoFactorChallengeId, heldAttemptId,
            succeeded: false,
            failureReason: LoginFailureReasons.PasswordChangeRequired,
            cancellationToken);
        user.ClearDomainEvents();

        _logger.LogInformation("Sign-in of user {UserId} waits for a new password", user.Id);

        return new LoginResponse
        {
            RequiresPasswordChange = true,
            PasswordChangeTicket = PasswordChangeTicket
                .For(user, authenticationMethods, persistent, attemptId, _timeProvider.GetUtcNow().UtcDateTime)
                .Sign(_credentialHasher)
        };
    }

    /// <summary>
    /// Mints the IdP session of this sign-in, or null when that failed (logged).
    /// </summary>
    private async Task<(Guid Id, string Token, DateTime ExpiresAt)?> MintIdpSessionAsync(
        User user,
        bool persistent,
        DateTime nowUtc,
        string? ipAddress,
        string? userAgent,
        string? deviceId,
        AuthenticationMethods authenticationMethods,
        CancellationToken cancellationToken)
    {
        try
        {
            var plainIdpToken = _jwtTokenService.GenerateRefreshToken();
            var idpSession = IdpSession.Create(
                Guid.NewGuid(),
                user.Id,
                _credentialHasher.Hash(CredentialPurpose.IdpSession, plainIdpToken),
                persistent,
                _idpSettings.IdpSessionLifetimeFor(persistent),
                nowUtc,
                ipAddress,
                userAgent,
                authenticationMethods,
                // Carried onto the codes this session issues, so a server-side
                // application's sign-in is filed under this browser (OI-178).
                deviceId);
            await _idpSessionRepository.CreateAsync(idpSession, cancellationToken);
            return (idpSession.Id, plainIdpToken, idpSession.ExpiresAt);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to create IdP session for user {UserId}", user.Id);
            return null;
        }
    }

    /// <summary>
    /// Ends the IdP session of a sign-in that was refused or failed after minting it. Its token was handed to
    /// nobody, so a failure here is logged and changes nothing about the answer.
    /// </summary>
    private async Task EndUnusedIdpSessionAsync(Guid idpSessionId, Guid userId)
    {
        try
        {
            await _credentialRevocation.RevokeIdpSessionByIdAsync(idpSessionId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to end the unused IdP session {IdpSessionId} of a sign-in that did not complete for user {UserId}",
                idpSessionId, userId);
        }
    }

    /// <summary>
    /// Writes the sign-in's outcome as exactly one row, whichever way it ended.
    ///
    /// A sign-in that went through a second factor already has a row — opened by
    /// the challenge service in the earlier request — so its outcome settles that
    /// row. One that was held for a new password has a row too, and its end settles
    /// it (OI-318). Everything else has no row yet and inserts one. Every caller here
    /// goes through this method so the branches cannot drift into disagreeing
    /// about how many rows a single sign-in produces.
    /// </summary>
    /// <returns>
    /// The row's id (S25, AD6): the new row's own, or the settled one's; null when
    /// no row was found waiting to be settled.
    /// </returns>
    private async Task<Guid?> RecordOutcomeAsync(
        User user,
        string? ipAddress,
        string? userAgent,
        Guid? applicationId,
        Guid? twoFactorChallengeId,
        Guid? heldAttemptId,
        bool succeeded,
        string? failureReason,
        CancellationToken cancellationToken)
    {
        if (heldAttemptId.HasValue)
        {
            return await _loginAttemptRepository.SettleHeldSignInAsync(
                heldAttemptId.Value, succeeded, failureReason, ipAddress, userAgent, cancellationToken);
        }

        if (twoFactorChallengeId.HasValue)
        {
            return await _loginAttemptRepository.ResolveTwoFactorCeremonyAsync(
                twoFactorChallengeId.Value, succeeded, failureReason, ipAddress, userAgent, cancellationToken);
        }

        var attempt = succeeded
            ? LoginAttempt.CreateSuccess(user.Id, user.Email, ipAddress, userAgent, applicationId: applicationId)
            : LoginAttempt.CreateFailure(
                user.Email, failureReason!, ipAddress, userAgent, user.Id, applicationId: applicationId);

        await _loginAttemptRepository.CreateAsync(attempt, cancellationToken);
        return attempt.Id;
    }

    /// <summary>
    /// Records the device this sign-in came from in the ledger, and says whether the
    /// account was seen on it before and whether its owner should be told. Publishes
    /// nothing: the caller sends the notice once the sign-in is recorded.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Takes the signature and label already computed for the session row rather than
    /// deriving its own: the ledger's key must be the same key the session carries, or
    /// the two can never be joined.
    /// </para>
    /// <para>
    /// The ledger is written whether or not <see cref="NotificationSettings.NewDeviceAlertEnabled"/>
    /// is on: a period with alerts off used to leave it empty, and the next device after
    /// switching them back on was then taken for the account's first and passed in silence.
    /// </para>
    /// <para>
    /// Never throws. A failure is a Warning line and <see cref="DeviceSighting.Unknown"/>:
    /// every successful sign-in passes through here (password, provider, second factor,
    /// emailed code, passkey, email verification, registration, account recovery, code
    /// exchange) and none may fail because a notice could not be arranged.
    /// </para>
    /// </remarks>
    /// <param name="platformSignIn">
    /// Whether the sign-in is the platform's own (no application id): one that sent no
    /// identifier is then a new device every time (OI-305, rule 2).
    /// </param>
    /// <param name="prior">The account's previous sign-in, from the statement that recorded this one.</param>
    /// <param name="nowUtc">The sign-in's instant: the floor is measured from it and the stamp takes it.</param>
    internal async Task<DeviceSighting> TrackDeviceAsync(
        User user,
        string deviceHash,
        string? legacySignature,
        string? deviceName,
        bool platformSignIn,
        PriorSignIn prior,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        try
        {
            return await RecordSightingAsync(
                user, deviceHash, legacySignature, deviceName, platformSignIn, prior, nowUtc, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to record the device of a sign-in for user {UserId}", user.Id);
            return DeviceSighting.Unknown;
        }
    }

    private async Task<DeviceSighting> RecordSightingAsync(
        User user,
        string deviceHash,
        string? legacySignature,
        string? deviceName,
        bool platformSignIn,
        PriorSignIn prior,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        // Known only when the browser named itself. A signature built without its
        // identifier is the browser family and the system alone, which many people
        // share, so it identifies nothing. legacySignature is null exactly when no
        // identifier was sent.
        var identified = legacySignature is not null;

        var known = await _knownDeviceRepository.GetAsync(user.Id, deviceHash, cancellationToken);
        if (known is not null)
        {
            known.Touch(deviceName);
            await _knownDeviceRepository.UpsertAsync(known, cancellationToken);

            if (identified)
            {
                return new DeviceSighting(DeviceNovelty.Known, AlertEligible: false);
            }

            // An application's sign-in (the code exchange) without an identifier keeps
            // its silence: rule 2 is the owner's rule for the platform's own sign-in
            // (D-199-1), the password-holder's path runs through a platform sign-in,
            // and rule 3 closes the adoption door, so this silence protects no
            // attacker of that path. Since D-305-1 (b) a public exchange whose code
            // carries an identifier is named by it and never reaches here.
            if (!platformSignIn)
            {
                return new DeviceSighting(DeviceNovelty.New, AlertEligible: false);
            }

            // A platform sign-in that sent no identifier is a new device, every time
            // (OI-305, rule 2, the owner's decision D-199-1): a row under the same
            // browser family and system, which anyone can match by sending that user
            // agent, must never silence the notice. Same rules as a new device: alerts
            // on, the account signed in before, outside the per-person floor. The
            // conditional stamp decides, not the read of the floor: of two such sign-ins
            // arriving together, only the one whose stamp lands sends the notice.
            // Across different signatures the race stays the insert's, as before.
            var due = await IsNoticeDueAsync(user.Id, prior, nowUtc, cancellationToken);
            var stamped = due && await _knownDeviceRepository.StampAlertAsync(
                user.Id, deviceHash, nowUtc,
                nowUtc - _notificationSettings.NewDeviceAlertMinInterval, cancellationToken);

            return new DeviceSighting(DeviceNovelty.New, AlertEligible: stamped);
        }

        // Before treating this as a browser we have never seen, check whether it
        // is one we recorded under its pre-header signature: only a row first seen
        // before the header shipped (OI-305, rule 3). Only reached on a miss, so a
        // recognised browser still costs a single lookup.
        if (legacySignature is not null
            && await _knownDeviceRepository.AdoptLegacySignatureAsync(
                user.Id, legacySignature, deviceHash,
                UserKnownDevice.IdentifierHeaderShippedAtUtc, cancellationToken))
        {
            var adopted = await _knownDeviceRepository.GetAsync(
                user.Id, deviceHash, cancellationToken);

            if (adopted is not null)
            {
                adopted.Touch(deviceName);
                await _knownDeviceRepository.UpsertAsync(adopted, cancellationToken);
            }

            // Deliberately no alert: the same browser under a better name is not
            // a new device, and saying so would be the false alarm this whole
            // reconciliation exists to prevent. Not Known either: the old row was
            // keyed without the identifier, so it never proved this browser.
            return new DeviceSighting(DeviceNovelty.New, AlertEligible: false);
        }

        var mayAlert = await IsNoticeDueAsync(user.Id, prior, nowUtc, cancellationToken);

        // The insert decides: two concurrent sign-ins from the same new device
        // both reach here, and only the one that actually created the row is the
        // discovery. The stamp travels with the insert, so LastAlertSentAt is
        // written exactly when the notice is due.
        var inserted = await _knownDeviceRepository.UpsertAsync(
            UserKnownDevice.Create(
                user.Id,
                deviceHash,
                deviceName,
                mayAlert ? nowUtc : null),
            cancellationToken);

        return new DeviceSighting(DeviceNovelty.New, AlertEligible: mayAlert && inserted);
    }

    /// <summary>
    /// Whether a new device's notice is due, before the write that decides which request
    /// sends it. The account's very first sign-in stays quiet: it would be reporting the
    /// sign-in being performed right now, moments after registering. "First" is the
    /// database's own record of the previous sign-in, never an empty ledger: a ledger left
    /// empty by alerts that were off, or by an account older than the ledger, must not hide
    /// the next new device. An unknown reading counts as signed in before.
    /// </summary>
    private async Task<bool> IsNoticeDueAsync(
        Guid userId, PriorSignIn prior, DateTime nowUtc, CancellationToken cancellationToken) =>
        _notificationSettings.NewDeviceAlertEnabled
            && prior.HasSignedInBefore
            && !await IsWithinAlertFloorAsync(userId, nowUtc, cancellationToken);

    /// <summary>
    /// Whether the account was told about a new device within the last
    /// <see cref="NotificationSettings.NewDeviceAlertMinInterval"/>. Per user, not per
    /// device, on purpose: someone who clears site data every session presents a new
    /// signature every time, and a per-device floor would be one email per sign-in.
    /// </summary>
    private async Task<bool> IsWithinAlertFloorAsync(
        Guid userId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var lastAlertAt = await _knownDeviceRepository.GetLastAlertAtAsync(userId, cancellationToken);
        return lastAlertAt.HasValue
            && nowUtc - lastAlertAt.Value < _notificationSettings.NewDeviceAlertMinInterval;
    }

    /// <summary>
    /// Publishes the new-device notice after the sign-in's rows are written. Not
    /// cancellable by the caller: the sign-in is committed, and its notice must not
    /// depend on the client waiting. The handler catches its own failures, so this
    /// guard only meets a fault in dispatch itself; either way the sign-in stands.
    /// </summary>
    private async Task PublishNewDeviceNoticeAsync(
        User user, string? deviceName, string? ipAddress, DateTime signedInAtUtc)
    {
        try
        {
            await _publisher.Publish(
                new NewDeviceSignInEvent(
                    user.Id,
                    user.Email,
                    user.NameToShow,
                    deviceName,
                    ipAddress,
                    signedInAtUtc),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to publish the new-device notice for user {UserId}", user.Id);
        }
    }

    /// <summary>
    /// Publishes the platform sign-in for its comparison with the account's history and the
    /// decision of its notice (S25, AD7, AD10), after every row. Not cancellable by the
    /// caller, for the same reason as the notice. The handler is the isolation boundary,
    /// bounds its own time and never throws; this guard only meets a fault in dispatch
    /// itself, and the sign-in stands.
    /// </summary>
    /// <remarks>
    /// The address the caller passed is compared only when it is the address the gateway
    /// stated for this request: a caller that passes another one gets
    /// <see cref="ClientAddressProvenance.Socket"/>, and its address is never compared.
    /// </remarks>
    /// <returns>
    /// Whether the hand-over completed. False only when publishing threw: with its one
    /// handler that never throws, the notice was then not decided, and the caller sends the
    /// new-device notice itself.
    /// </returns>
    private async Task<bool> PublishSignInSucceededAsync(
        User user,
        string? ipAddress,
        DeviceSighting sighting,
        string? deviceName,
        PriorSignIn prior,
        Guid? currentAttemptId,
        Guid sessionId,
        DateTimeOffset signedInAt)
    {
        try
        {
            await _publisher.Publish(
                new SignInSucceededEvent(
                    EventId: Guid.NewGuid(),
                    UserId: user.Id,
                    Email: user.Email,
                    DisplayName: user.NameToShow,
                    Novelty: sighting.Novelty,
                    AlertEligible: sighting.AlertEligible,
                    DeviceName: deviceName,
                    IpAddress: ipAddress,
                    Provenance: _requestClientAddress.Current.ProvenanceOf(ipAddress),
                    SignInAt: signedInAt.UtcDateTime,
                    SessionId: sessionId,
                    CurrentAttemptId: currentAttemptId,
                    PriorSignInKnown: prior.IsKnown,
                    PriorLastLoginUtc: prior.LastLoginUtc,
                    AccountCreatedAt: user.CreatedAt,
                    TriggeredBy: user.Id,
                    OccurredAt: signedInAt),
                CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to publish the sign-in for its comparison with the history of user {UserId}", user.Id);
            return false;
        }
    }
}
