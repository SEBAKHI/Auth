using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Authentication;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Auth.Domain.ValueObjects;

namespace Auth.Infrastructure.Authentication;

/// <summary>
/// Composes session termination, refresh-token revocation, session-id
/// blacklisting and IdP SSO session removal into the single credential-kill
/// primitive shared by the session-management endpoints and every account
/// deletion flow.
/// </summary>
public class CredentialRevocationService : ICredentialRevocationService
{
    private readonly IUserSessionRepository _sessionRepository;
    private readonly IRefreshTokenRepository _refreshTokenRepository;
    private readonly IIdpSessionRepository _idpSessionRepository;
    private readonly ITokenBlacklistService _blacklistService;
    private readonly ICredentialHasher _credentialHasher;
    private readonly IOptionsMonitor<JwtSettings> _jwtSettings;
    private readonly IIdpSessionReader _idpSessionReader;
    private readonly IOptionsSnapshot<IdentityProviderSettings> _idpSettings;
    private readonly IPublisher _publisher;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CredentialRevocationService> _logger;

    /// <summary>
    /// The most reads one single logout makes. Two consecutive empty reads end it; the cap only
    /// bounds a read that keeps failing to come back empty (a session whose end keeps failing).
    /// </summary>
    private const int MaxSingleLogoutReads = 5;

    public CredentialRevocationService(
        IUserSessionRepository sessionRepository,
        IRefreshTokenRepository refreshTokenRepository,
        IIdpSessionRepository idpSessionRepository,
        ITokenBlacklistService blacklistService,
        ICredentialHasher credentialHasher,
        IOptionsMonitor<JwtSettings> jwtSettings,
        IIdpSessionReader idpSessionReader,
        IOptionsSnapshot<IdentityProviderSettings> idpSettings,
        IPublisher publisher,
        TimeProvider timeProvider,
        ILogger<CredentialRevocationService> logger)
    {
        _sessionRepository = sessionRepository;
        _refreshTokenRepository = refreshTokenRepository;
        _idpSessionRepository = idpSessionRepository;
        _blacklistService = blacklistService;
        _credentialHasher = credentialHasher;
        _jwtSettings = jwtSettings;
        _idpSessionReader = idpSessionReader;
        _idpSettings = idpSettings;
        _publisher = publisher;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Read per call, so a console change applies to the next sign-out (OI-155).
    /// </summary>
    private bool SingleLogoutEnabled => _idpSettings.Value.SingleLogoutEnabled;

    /// <inheritdoc />
    public async Task<int> TerminateSessionsAsync(
        Guid userId,
        Guid? exceptSessionId,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken)
    {
        // What the statement ended is what is killed below: no read comes before it, so none can
        // miss a session or, by failing, keep them all.
        var ended = exceptSessionId.HasValue
            ? await _sessionRepository.TerminateOtherSessionsAsync(
                userId, exceptSessionId.Value, reason, cancellationToken)
            : await _sessionRepository.TerminateAllForUserAsync(userId, reason, cancellationToken);

        await KillEndedAsync(userId, ended, revokedBy, reason);

        _logger.LogInformation(
            "Terminated {SessionCount} sessions for user {UserId}",
            ended.Count, userId);

        await PublishSessionsEndedAsync(
            userId, Told(ended), applicationsKnown: true, SessionEndOrigin.Elsewhere, revokedBy);

        return ended.Count;
    }

    /// <summary>
    /// What follows the end of the sessions' rows (OI-114). The rows are the act: from their commit on no
    /// refresh of these sessions is answered, so nothing here can fail it, and nothing here takes a token a
    /// client can cancel. Their ids are blacklisted, so their access tokens are rejected now, and then their
    /// refresh tokens are revoked: every one is tried, and those that failed are one line at Error.
    /// </summary>
    private async Task KillEndedAsync(
        Guid userId, IReadOnlyList<UserSession> ended, Guid? revokedBy, string reason)
    {
        await AfterCommit.RunAsync(_logger, userId, "reject the access tokens of the ended sessions", () =>
        {
            foreach (var session in ended)
            {
                _blacklistService.BlacklistSession(session.Id.ToString(), session.ExpiresAt);
            }

            return Task.CompletedTask;
        });

        await AfterCommit.RunAsync(_logger, userId, "revoke the refresh tokens of the ended sessions", async () =>
        {
            var failures = new List<Exception>();
            foreach (var session in ended)
            {
                try
                {
                    await _refreshTokenRepository.RevokeBySessionIdAsync(
                        session.Id, revokedBy, reason, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    failures.Add(ex);
                }
            }

            if (failures.Count > 0)
            {
                throw new AggregateException(failures);
            }
        });
    }

    /// <summary>The ended sessions as their applications are told of them, with the application each row names.</summary>
    private static List<SessionEnded> Told(IEnumerable<UserSession> ended) =>
        [.. ended.Select(session => new SessionEnded(session.Id, session.ApplicationId))];

    /// <inheritdoc />
    public async Task<int> TerminateSessionsByDeviceAsync(
        Guid userId,
        string deviceHash,
        string reason,
        CancellationToken cancellationToken)
    {
        var sessions = await _sessionRepository.GetActiveByDeviceHashAsync(
            userId, deviceHash, cancellationToken);

        var ended = new List<UserSession>();
        try
        {
            foreach (var session in sessions)
            {
                // What a session holds is revoked whatever its row said, as in TerminateSessionAsync. It is
                // counted and told only when this call ended it: another act that ended it first told it.
                if (await _sessionRepository.TerminateAsync(session.Id, userId, reason, cancellationToken))
                {
                    ended.Add(session);
                }

                await KillEndedAsync(userId, [session], userId, reason);
            }

            _logger.LogInformation(
                "Terminated {SessionCount} sessions for user {UserId} on one device",
                ended.Count, userId);
        }
        finally
        {
            // Each row is an act of its own: the ones ended before one that could not be
            // are told (review F7). Never throws.
            await PublishSessionsEndedAsync(
                userId, Told(ended), applicationsKnown: true, SessionEndOrigin.Elsewhere, userId);
        }

        return ended.Count;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Auth.Domain.Entities.UserSession>> EnforceConcurrentSessionLimitAsync(
        Guid userId,
        int maxSessions,
        string reason,
        CancellationToken cancellationToken)
    {
        if (maxSessions <= 0)
        {
            return [];
        }

        // The repository decides which sessions lose and ends them in one
        // statement; only the rows it actually changed come back, so none is
        // killed twice when two sign-ins race.
        var evicted = await _sessionRepository.TerminateBeyondLimitAsync(
            userId, maxSessions, reason, cancellationToken);

        // revokedBy is the user themselves: no administrator asked for this,
        // it is the account's own policy catching up with its own sign-in.
        await KillEndedAsync(userId, evicted, userId, reason);

        if (evicted.Count > 0)
        {
            _logger.LogInformation(
                "Terminated {SessionCount} sessions for user {UserId} over the concurrent session limit of {MaxSessions}",
                evicted.Count, userId, maxSessions);
        }

        await PublishSessionsEndedAsync(
            userId, Told(evicted), applicationsKnown: true, SessionEndOrigin.Elsewhere, userId);

        return evicted;
    }

    /// <inheritdoc />
    public Task TerminateSessionAsync(
        Guid sessionId, Guid userId, Guid? revokedBy, string reason, CancellationToken cancellationToken) =>
        TerminateSessionAsync(sessionId, userId, revokedBy, reason, SessionEndOrigin.Elsewhere, cancellationToken);

    /// <inheritdoc />
    public async Task TerminateSessionAsync(
        Guid sessionId, Guid userId, Guid? revokedBy, string reason, SessionEndOrigin origin, CancellationToken cancellationToken)
    {
        // Same three moves every other path here makes, aimed at one session:
        // end the row, blacklist the id so the access token already out there
        // stops working now, and revoke what is left of its refresh tokens.
        // The row first (OI-114): it is the act, and from its commit on nothing
        // renews, so what follows cannot fail it: the session is off the person's
        // list by then, and there is nothing left to press again. The tokens are
        // revoked whatever the row said: one that had already ended may still
        // have some.
        await _sessionRepository.TerminateAsync(sessionId, userId, reason, cancellationToken);

        // The session row's own expiry is deliberately not read back: it may
        // already be gone, and this must stay one round trip on a path that is
        // answering an attack in progress.
        await AfterCommit.RunAsync(_logger, userId, "reject the access tokens of the ended session", () =>
        {
            _blacklistService.BlacklistSession(sessionId.ToString(), AccessTokenAcceptanceHorizon());
            return Task.CompletedTask;
        });
        await AfterCommit.RunAsync(_logger, userId, "revoke the refresh tokens of the ended session", () =>
            _refreshTokenRepository.RevokeBySessionIdAsync(sessionId, revokedBy, reason, CancellationToken.None));

        _logger.LogInformation(
            "Terminated session {SessionId}: {Reason}", sessionId, reason);

        // Its application is not known here, by design (no read): the sender reads the row.
        await PublishSessionsEndedAsync(
            userId: null, [new SessionEnded(sessionId, null)], applicationsKnown: false, origin, revokedBy);
    }

    /// <inheritdoc />
    public async Task<int> TerminateApplicationSessionsAsync(
        Guid applicationId,
        Guid? userId,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken)
    {
        // Every session either step reaches is blacklisted, each once. The ended
        // rows alone miss a session whose row had already ended while a refresh
        // token of it was left unrevoked: an access token of that session may
        // still be accepted, and the refresh token names it. Both statements return
        // only what THIS call changed, so a repeat adds nothing. Ids alone come
        // back, hence the shared horizon rather than a row's expiry.
        var blacklistedUntil = AccessTokenAcceptanceHorizon();

        // The rows first (OI-114): they are the act, and once they have ended no refresh
        // of these sessions is answered, so what follows cannot fail it.
        var ended = userId.HasValue
            ? await _sessionRepository.TerminateForUserAndApplicationAsync(
                userId.Value, applicationId, reason, cancellationToken)
            : await _sessionRepository.TerminateForApplicationAsync(
                applicationId, reason, cancellationToken);
        await BlacklistSessionsAsync(ended);

        IReadOnlyList<Guid> none = [];
        var revokedSessions = await AfterCommit.RunAsync(
            _logger,
            userId,
            $"revoke the refresh tokens of application {applicationId}",
            () => userId.HasValue
                ? _refreshTokenRepository.RevokeForUserAndApplicationAsync(
                    userId.Value, applicationId, revokedBy, reason, CancellationToken.None)
                : _refreshTokenRepository.RevokeAllForApplicationAsync(
                    applicationId, revokedBy, reason, CancellationToken.None),
            whenItFails: none);
        var revokedOnly = revokedSessions.Except(ended).ToList();
        await BlacklistSessionsAsync(revokedOnly);

        List<Guid> killed = [.. ended, .. revokedOnly];
        _logger.LogInformation(
            "Killed {SessionCount} sessions of application {ApplicationId} (user {UserId}): {RevokedCount} with live refresh tokens revoked, {EndedCount} rows ended. {Reason}",
            killed.Count, applicationId, userId, revokedSessions.Count, ended.Count, reason);

        // Told even when the revocation failed, as every ending here is: a repeat finds
        // these rows ended, and would never name them. Never throws.
        await PublishSessionsEndedAsync(
            userId, [.. killed.Select(id => new SessionEnded(id, applicationId))],
            applicationsKnown: true, SessionEndOrigin.Elsewhere, revokedBy);

        return killed.Count;

        Task BlacklistSessionsAsync(IReadOnlyList<Guid> sessionIds) =>
            AfterCommit.RunAsync(
                _logger, userId, $"reject the access tokens of the ended sessions of application {applicationId}", () =>
                {
                    foreach (var sessionId in sessionIds)
                    {
                        _blacklistService.BlacklistSession(sessionId.ToString(), blacklistedUntil);
                    }

                    return Task.CompletedTask;
                });
    }

    /// <summary>
    /// The expiry asked for a killed session's id when no session row says more: the
    /// last moment a token issued right now could be accepted under the live settings.
    /// </summary>
    /// <remarks>
    /// Only what this caller asks for. The rule is the blacklist's own floor
    /// (<see cref="TokenBlacklistService.BlacklistSession"/>, X04): no session entry is
    /// kept less than <see cref="RevocationHorizon.User"/> from now, because a token
    /// issued before a lifetime was lowered, or under a session row shorter than it,
    /// outlives both this value and the row's expiry.
    /// </remarks>
    private DateTime AccessTokenAcceptanceHorizon()
    {
        var jwt = _jwtSettings.CurrentValue;
        return DateTime.UtcNow + jwt.AccessTokenLifetime + jwt.ClockSkew;
    }

    /// <inheritdoc />
    public Task<int> RevokeAllCredentialsAsync(
        Guid userId,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken)
    {
        return RevokeCredentialsAsync(
            userId,
            exceptSessionId: null,
            exceptIdpSessionToken: null,
            revokedBy,
            reason,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<int> RevokeCredentialsAsync(
        Guid userId,
        Guid? exceptSessionId,
        string? exceptIdpSessionToken,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken) =>
        RevokeAsync(
            userId, alreadyEnded: null, exceptSessionId, exceptIdpSessionToken, revokedBy, reason, cancellationToken);

    /// <inheritdoc />
    public Task<int> RevokeCredentialsAfterEndingAsync(
        Guid userId,
        IReadOnlyList<UserSession> ended,
        Guid? exceptSessionId,
        string? exceptIdpSessionToken,
        Guid? revokedBy,
        string reason) =>
        RevokeAsync(
            userId, ended, exceptSessionId, exceptIdpSessionToken, revokedBy, reason, CancellationToken.None);

    /// <param name="alreadyEnded">The sessions the caller ended itself, with the person's browsers, in its own
    /// transaction; null to end them here.</param>
    private async Task<int> RevokeAsync(
        Guid userId,
        IReadOnlyList<UserSession>? alreadyEnded,
        Guid? exceptSessionId,
        string? exceptIdpSessionToken,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken)
    {
        // The act: the rows and the browsers' single sign-on, in one transaction (OI-114). The SSO
        // sessions live in their own table with their own lifetime and are invisible to every
        // UserSessions operation, so they are named there explicitly. If it fails, nothing has
        // changed, nothing below runs, and the caller hears it.
        var exceptIdpSession = IdpSessionCandidates.ToSpare(_credentialHasher, exceptIdpSessionToken);
        var ended = alreadyEnded ?? await _sessionRepository.TerminateWithBrowsersAsync(
            userId, new SessionEnding(exceptSessionId, reason, exceptIdpSession), cancellationToken);

        // From here on it is done, and no step can fail it, nor stop the ones after it.
        await KillEndedAsync(userId, ended, revokedBy, reason);

        // Session-less refresh tokens (legacy/device flows) are reachable only by
        // a blanket revocation, which would also kill the spared session's token
        // — so they are swept only when nothing is being spared.
        var swept = UserTokenRevocation.None;
        if (exceptSessionId is null)
        {
            // Its sessions are told with the rows ended above (amendment A-D4): a
            // live token left under a row that had already ended is found only here.
            // A sign-in that came between the two transactions ends with it, its
            // browser too.
            swept = await AfterCommit.RunAsync(
                _logger,
                userId,
                "revoke every refresh token",
                () => _refreshTokenRepository.RevokeAllWithBrowsersAsync(
                    userId, exceptIdpSession, revokedBy, reason, CancellationToken.None),
                whenItFails: UserTokenRevocation.None);

            // The rows ended above blacklist one sid each, which misses any access
            // token of a session that had already ended: an earlier call that failed
            // half way may have left it accepted. This one is keyed on the user and
            // the instant, so it covers every access token issued before now
            // regardless of what the session table knows — which is what makes
            // "revoke everything" idempotent on the access-token dimension rather
            // than only on the refresh dimension.
            //
            // Gated on nothing being spared, for the same reason the sweep above
            // is: sparing a session means keeping its access token alive.
            await AfterCommit.RunAsync(_logger, userId, "reject every access token issued until now", () =>
            {
                _blacklistService.BlacklistAllUserTokens(userId, DateTime.UtcNow);
                return Task.CompletedTask;
            });
        }

        _logger.LogInformation(
            "Revoked credentials for user {UserId}: {SessionCount} sessions and the single sign-on of their browsers. {Reason}",
            userId, ended.Count, reason);

        await PublishSessionsEndedAsync(
            userId, SessionEnded.EachOnce(Told(ended).Concat(swept.Sessions)), applicationsKnown: true,
            SessionEndOrigin.Elsewhere, revokedBy);

        return ended.Count;
    }

    /// <inheritdoc />
    public Task NotifySessionsEndedAsync(
        Guid userId, IReadOnlyList<SessionEnded> sessions, SessionEndOrigin origin, Guid? triggeredBy) =>
        PublishSessionsEndedAsync(userId, sessions, applicationsKnown: true, origin, triggeredBy);

    /// <inheritdoc />
    public Task<int> RevokeIdpSessionsAsync(
        Guid userId,
        string? exceptIdpSessionToken,
        CancellationToken cancellationToken)
    {
        return _idpSessionRepository.RevokeAllForUserExceptAsync(
            userId, IdpSessionCandidates.ToSpare(_credentialHasher, exceptIdpSessionToken), cancellationToken);
    }

    /// <inheritdoc />
    public async Task RevokeIdpSessionAsync(string? idpSessionToken, CancellationToken cancellationToken)
    {
        await RevokeIdpSessionForSignOutAsync(idpSessionToken, signedInUserId: null);
    }

    /// <inheritdoc />
    public async Task RevokeIdpSessionAsync(
        string? idpSessionToken, Guid signedInUserId, CancellationToken cancellationToken)
    {
        await RevokeIdpSessionForSignOutAsync(idpSessionToken, signedInUserId);
    }

    /// <summary>
    /// The browser's SSO session ends whoever it belongs to, as before OI-155. The sign-ins born
    /// from it end only when it is the signed-in user's own, or when no user is named.
    /// </summary>
    private async Task RevokeIdpSessionForSignOutAsync(string? idpSessionToken, Guid? signedInUserId)
    {
        if (string.IsNullOrEmpty(idpSessionToken))
        {
            return;
        }

        // Without the caller's token, from the lookup on (OI-155): a client that disconnects must
        // not stop the sign-out before the session, or the sign-ins born from it, have ended.
        var idpSession = await FindIdpSessionNamedByCookieAsync(
            _credentialHasher.Candidates(CredentialPurpose.IdpSession, idpSessionToken), CancellationToken.None);
        if (idpSession is { IsRevoked: false })
        {
            idpSession.Revoke();
            await _idpSessionRepository.UpdateAsync(idpSession, CancellationToken.None);
        }

        if (idpSession is null)
        {
            return;
        }

        // A sign-out from a tab left open by someone else (the browser now holds another person's
        // cookie) must not end THAT person's applications.
        if (signedInUserId is { } signedIn && signedIn != idpSession.UserId)
        {
            _logger.LogInformation(
                "Sign-out of user {UserId} presented the IdP session of user {OwnerId}; its sign-ins are not ended",
                signedIn, idpSession.UserId);
            return;
        }

        // A sign-out in this browser (OI-155). Live or not: a person who signs out means the
        // browser, and chains still linked to a session that already went idle are theirs too,
        // also when a read has already ended it as idle.
        await EndSignInsBornFromIdpSessionAsync(
            idpSession.UserId, idpSession.Id, SingleLogoutTriggers.SignOut, signedInUserId ?? idpSession.UserId);
    }

    /// <summary>
    /// The SSO session a sign-out's cookie names, for the two explicit ends of a browser's session:
    /// a sign-out there, and a sign-in replacing it. The live session first, as every reader finds
    /// it. With single logout on, also a revoked one (OI-155): an earlier read, most often the
    /// authorize step of the next person's sign-in, may already have ended it as idle, and the
    /// sign-ins born from it must still end. Off, a revoked session is not looked up at all, as
    /// before. The authorize reader never comes here, so a revoked cookie still signs nobody in.
    /// </summary>
    private async Task<IdpSession?> FindIdpSessionNamedByCookieAsync(
        CredentialHashCandidates candidates, CancellationToken cancellationToken)
    {
        var live = await _idpSessionRepository.GetByTokenHashAsync(candidates, cancellationToken);
        if (live is not null || !SingleLogoutEnabled)
        {
            return live;
        }

        return await _idpSessionRepository.GetByTokenHashIncludingRevokedAsync(candidates, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> RevokeIdpSessionOfSessionOwnerAsync(string? idpSessionToken, Guid sessionId)
    {
        // Off, exactly as before this path existed: a sign-out without its refresh cookie ends
        // nothing, and nothing is looked up.
        if (string.IsNullOrEmpty(idpSessionToken) || !SingleLogoutEnabled)
        {
            return false;
        }

        // Without the caller's token, as every sign-out here: a browser that leaves mid-request
        // must not stop it before the sign-ins born in it have ended.
        var session = await _sessionRepository.GetByIdAsync(sessionId, CancellationToken.None);
        if (session is null)
        {
            _logger.LogInformation(
                "Cookie sign-out without a refresh cookie named unknown session {SessionId}; nothing is ended", sessionId);
            return false;
        }

        var idpSession = await FindIdpSessionNamedByCookieAsync(
            _credentialHasher.Candidates(CredentialPurpose.IdpSession, idpSessionToken), CancellationToken.None);
        if (idpSession is null)
        {
            return false;
        }

        // The person the app's session belonged to, and no one else: a tab left open by one person
        // in a browser that now holds another person's cookie ends nothing of theirs, not even
        // their SSO session (the stale-tab rule of the sign-outs above, here before any write,
        // since no refresh token proves who is signing out).
        if (idpSession.UserId != session.UserId)
        {
            _logger.LogInformation(
                "Cookie sign-out without a refresh cookie for user {UserId} presented the IdP session of user {OwnerId}; nothing is ended",
                session.UserId, idpSession.UserId);
            return false;
        }

        if (!idpSession.IsRevoked)
        {
            idpSession.Revoke();
            await _idpSessionRepository.UpdateAsync(idpSession, CancellationToken.None);
        }

        await EndSignInsBornFromIdpSessionAsync(
            idpSession.UserId, idpSession.Id, SingleLogoutTriggers.SignOut, session.UserId);
        return true;
    }

    /// <inheritdoc />
    public async Task<bool> RevokeIdpSessionByIdAsync(Guid idpSessionId, CancellationToken cancellationToken)
    {
        // Live by the one rule every reader applies (OI-154): not revoked, not past its lifetime,
        // and, for a browser session, not idle. A session that is not live signs nobody in, so
        // ending it is no news to report; the reader has already ended an idle one.
        if (!await _idpSessionReader.IsLiveAsync(idpSessionId, cancellationToken))
        {
            return false;
        }

        var idpSession = await _idpSessionRepository.GetByIdAsync(idpSessionId, cancellationToken);
        if (idpSession is not { IsRevoked: false })
        {
            return false;
        }

        idpSession.Revoke();
        await _idpSessionRepository.UpdateAsync(idpSession, cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public async Task ReplaceIdpSessionAsync(
        string? previousIdpSessionToken,
        Guid? signedInUserId,
        Guid? replacementIdpSessionId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(previousIdpSessionToken))
        {
            return;
        }

        var previous = await FindIdpSessionNamedByCookieAsync(
            _credentialHasher.Candidates(CredentialPurpose.IdpSession, previousIdpSessionToken), cancellationToken);

        if (SingleLogoutEnabled)
        {
            if (previous is not null)
            {
                await ReplaceWithSingleLogoutAsync(previous, signedInUserId, replacementIdpSessionId, cancellationToken);
            }

            return;
        }

        if (previous is not { IsRevoked: false })
        {
            return;
        }

        // Moved BEFORE the revocation: a call that stops between the two leaves
        // the chains on a live session, never a person's own chains on a dead one.
        // And only from a session that still signs the browser in: one already
        // idle or past its maximum, merely not revoked yet, has chains that are
        // already refused, and a new sign-in must not bring them back.
        if (signedInUserId is { } userId && previous.UserId == userId &&
            replacementIdpSessionId is { } replacement && replacement != previous.Id &&
            await _idpSessionReader.IsLiveAsync(previous.Id, cancellationToken))
        {
            var moved = await _refreshTokenRepository.RelinkIdpSessionAsync(
                userId, previous.Id, replacement, cancellationToken);

            _logger.LogInformation(
                "Moved {Count} refresh tokens of user {UserId} from IdP session {PreviousIdpSessionId} to {IdpSessionId}",
                moved, userId, previous.Id, replacement);
        }

        previous.Revoke();
        await _idpSessionRepository.UpdateAsync(previous, cancellationToken);
    }

    /// <summary>
    /// <see cref="ReplaceIdpSessionAsync"/> with single logout on (OI-155). The previous session
    /// may be live, idle or past its maximum with no read having ended it yet, or already revoked:
    /// the authorize step of the new sign-in reads it first and ends it if idle, and the lookup
    /// still finds it (<see cref="FindIdpSessionNamedByCookieAsync"/>). A revoked one is not
    /// revoked again; its chains are reached all the same. Only a row the retention sweep has
    /// deleted is no longer found.
    /// </summary>
    private async Task ReplaceWithSingleLogoutAsync(
        IdpSession previous, Guid? signedInUserId, Guid? replacementIdpSessionId, CancellationToken cancellationToken)
    {
        // Where the same person's chains moved, and whether every chain did or only the
        // applications' (the second move, after the revocation, repeats exactly this one).
        (Guid To, bool EveryChain)? move = null;

        if (signedInUserId is { } userId && previous.UserId == userId)
        {
            // The same person: nothing ends. Moved BEFORE the revocation, as in the switch-off
            // path. From a session that still signs the browser in, every chain moves. From one
            // that does not, a platform app's own chain never moves (it is already refused,
            // OI-154), and neither does an application's while its sign-ins end with their SSO
            // session (D-155-9): that chain is refused at its next refresh, and a new sign-in must
            // not bring it back. With that switch off, an application's chain moves whatever the
            // session's state (D-155-1 (a)), so a later sign-out in this browser still reaches it.
            if (replacementIdpSessionId is { } replacement && replacement != previous.Id)
            {
                var live = !previous.IsRevoked && await _idpSessionReader.IsLiveAsync(previous.Id, cancellationToken);
                if (live || !_idpSettings.Value.ApplicationSessionsEndWithSsoSession)
                {
                    move = (replacement, live);
                    var moved = await RelinkAsync(userId, previous.Id, move.Value, cancellationToken);

                    _logger.LogInformation(
                        "Moved {Count} refresh tokens of user {UserId} from IdP session {PreviousIdpSessionId} to {IdpSessionId}",
                        moved, userId, previous.Id, replacement);
                }
            }
        }

        if (!previous.IsRevoked)
        {
            previous.Revoke();
            await _idpSessionRepository.UpdateAsync(previous, cancellationToken);
        }

        if (move is { } done)
        {
            await MoveChainsWrittenDuringTheReplaceAsync(previous.UserId, previous.Id, done, cancellationToken);
        }

        // Another person signed in on this browser: the previous person's sign-ins born here end,
        // live or idle. An unknown person ends nothing more: it cannot be told from the same one.
        if (signedInUserId is { } otherUserId && previous.UserId != otherUserId)
        {
            await EndSignInsBornFromIdpSessionAsync(
                previous.UserId, previous.Id, SingleLogoutTriggers.OtherUserSignedIn, otherUserId);
        }
    }

    private Task<int> RelinkAsync(
        Guid userId, Guid fromIdpSessionId, (Guid To, bool EveryChain) move, CancellationToken cancellationToken) =>
        move.EveryChain
            ? _refreshTokenRepository.RelinkIdpSessionAsync(userId, fromIdpSessionId, move.To, cancellationToken)
            : _refreshTokenRepository.RelinkApplicationChainsAsync(userId, fromIdpSessionId, move.To, cancellationToken);

    /// <summary>
    /// The same person's second move, after the previous session's revocation (OI-155). A code
    /// redeemed from the previous session while the first move ran may have written its chain
    /// after that move read the chains, and before the revocation, so the exchange's own
    /// second read (<c>ExchangeAuthorizationCodeCommandHandler</c>) still found the session live.
    /// Write, then read, on both sides: the exchange writes the chain, then reads the session;
    /// this revokes the session, then reads the chains. Each statement commits on its own, so the
    /// exchange that misses the revocation wrote its chain before this read, and this read finds
    /// it. Moves only when the read finds a chain the first move would have moved, so a replace
    /// with nothing written meanwhile costs one read. Best effort: the person is signed in already.
    /// </summary>
    private async Task MoveChainsWrittenDuringTheReplaceAsync(
        Guid userId, Guid fromIdpSessionId, (Guid To, bool EveryChain) move, CancellationToken cancellationToken)
    {
        try
        {
            var left = await _refreshTokenRepository.GetLiveByIdpSessionAsync(userId, fromIdpSessionId, cancellationToken);
            if (!left.Any(token => move.EveryChain || token.ApplicationId is not null))
            {
                return;
            }

            var moved = await RelinkAsync(userId, fromIdpSessionId, move, cancellationToken);
            _logger.LogInformation(
                "Moved {Count} refresh tokens of user {UserId} written from IdP session {PreviousIdpSessionId} during its replacement to {IdpSessionId}",
                moved, userId, fromIdpSessionId, move.To);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "Could not move the refresh tokens of user {UserId} written from IdP session {PreviousIdpSessionId} during its replacement",
                userId, fromIdpSessionId);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EndedSignIn>> EndSignInsBornFromIdpSessionAsync(
        Guid userId, Guid idpSessionId, string trigger, Guid? endedBy)
    {
        if (!SingleLogoutEnabled)
        {
            return [];
        }

        // Each session once, and each session-less token once, across every pass.
        var ended = new List<EndedSignIn>();
        var endedSessions = new HashSet<Guid>();
        var revokedTokens = new HashSet<Guid>();

        // Why the read repeats (the race with a refresh, T11). A refresh that rotates one of these
        // tokens either loses, because a pass ended the session's row first and the refresh finds
        // none to hold (RefreshTokenRepository.TryRotateAsync), or wins, holding the row until its
        // replacement (same session, same IdP session) is committed. A read of this cascade can
        // still miss the replacement of a session it has not reached yet, which can sit where the
        // read already looked. The next read starts after that commit and finds it. So the cascade
        // ends only after two reads in a row found nothing: the first may have waited on a rotation,
        // the second sees its replacement.
        var emptyReadsInARow = 0;
        var successfulReads = 0;
        for (var read = 0; read < MaxSingleLogoutReads && emptyReadsInARow < 2; read++)
        {
            IReadOnlyList<RefreshToken> live;
            try
            {
                live = await _refreshTokenRepository.GetLiveByIdpSessionAsync(
                    userId, idpSessionId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                // A failed read proves nothing, so it never counts as an empty one; the next read
                // tries again, within the cap.
                _logger.LogWarning(ex,
                    "Single logout of IdP session {IdpSessionId} (user {UserId}) could not read the sign-ins born from it; {EndedCount} ended so far",
                    idpSessionId, userId, ended.Count);
                emptyReadsInARow = 0;
                continue;
            }

            successfulReads++;
            emptyReadsInARow = live.Count == 0 ? emptyReadsInARow + 1 : 0;

            foreach (var session in live.Where(t => t.SessionId.HasValue).GroupBy(t => t.SessionId!.Value))
            {
                if (await EndSessionAsync(session.Key, endedBy, idpSessionId, userId) && endedSessions.Add(session.Key))
                {
                    ended.Add(new EndedSignIn(session.Key, session.First().ApplicationId));
                }
            }

            foreach (var token in live.Where(t => !t.SessionId.HasValue))
            {
                // A token issued outside any session row has nothing else to end.
                token.Revoke(endedBy, TokenRevocationReasons.SingleLogout);
                if (await TryEndAsync(() => _refreshTokenRepository.UpdateAsync(token, CancellationToken.None),
                        idpSessionId, userId) &&
                    revokedTokens.Add(token.Id))
                {
                    ended.Add(new EndedSignIn(null, token.ApplicationId));
                }
            }
        }

        if (successfulReads == 0)
        {
            _logger.LogError(
                "Single logout of IdP session {IdpSessionId} (user {UserId}) ended nothing: no read of the sign-ins born from it succeeded",
                idpSessionId, userId);
        }
        else if (emptyReadsInARow < 2)
        {
            _logger.LogWarning(
                "Single logout of IdP session {IdpSessionId} (user {UserId}) stopped before two empty reads; a sign-in born from it may still be live",
                idpSessionId, userId);
        }

        if (ended.Count == 0)
        {
            return ended;
        }

        _logger.LogInformation(
            "Single logout of IdP session {IdpSessionId} (user {UserId}, {Trigger}): {EndedCount} sign-ins ended",
            idpSessionId, userId, trigger, ended.Count);

        // Every ended session, its application as its refresh token named it, row or no row (A-D3).
        await PublishSessionsEndedAsync(
            userId,
            [.. ended.Where(s => s.SessionId is not null).Select(s => new SessionEnded(s.SessionId!.Value, s.ApplicationId))],
            applicationsKnown: true, SessionEndOrigin.Elsewhere, endedBy);

        try
        {
            await _publisher.Publish(
                new SingleLogoutCompletedEvent(
                    Guid.NewGuid(), userId, idpSessionId, ended.Count, trigger, endedBy, _timeProvider.GetUtcNow()),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            // The sign-ins have ended; only the record of it failed. The sign-out still succeeds.
            _logger.LogWarning(ex,
                "Single logout of IdP session {IdpSessionId} (user {UserId}) ended {EndedCount} sign-ins, but publishing its event failed",
                idpSessionId, userId, ended.Count);
        }

        return ended;
    }

    /// <summary>
    /// Tells whoever listens which sessions a path ended (OI-155 PR B2, amendment A-D5): once per
    /// path, after its writes, without the request's token. Never throws: the sessions have ended,
    /// and only the notice of it failed (each application then learns at its next refresh).
    /// </summary>
    private async Task PublishSessionsEndedAsync(
        Guid? userId, IReadOnlyList<SessionEnded> sessions, bool applicationsKnown, SessionEndOrigin origin, Guid? triggeredBy)
    {
        if (sessions.Count == 0)
        {
            return;
        }

        try
        {
            await _publisher.Publish(
                new SessionsEndedEvent(
                    Guid.NewGuid(), userId, sessions, applicationsKnown, origin, triggeredBy, _timeProvider.GetUtcNow()),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Ended {SessionCount} sessions (user {UserId}), but publishing SessionsEndedEvent failed; their applications learn at their next refresh",
                sessions.Count, userId);
        }
    }

    /// <summary>
    /// The three moves of <see cref="TerminateSessionAsync(Guid, Guid, Guid?, string, CancellationToken)"/> for one session of a single logout,
    /// each kept apart: the session counts as ended once its row ended or its refresh tokens are
    /// revoked, since either alone stops it renewing, even when the other fails. Its id is
    /// blacklisted in every case, because a session whose tokens are gone is not read again.
    /// </summary>
    /// <returns>Whether the session can no longer renew.</returns>
    private async Task<bool> EndSessionAsync(Guid sessionId, Guid? endedBy, Guid idpSessionId, Guid userId)
    {
        var rowEnded = await TryEndAsync(
            () => _sessionRepository.TerminateAsync(
                sessionId, userId, TokenRevocationReasons.SingleLogout, CancellationToken.None),
            idpSessionId, userId);

        var tokensRevoked = await TryEndAsync(
            () => _refreshTokenRepository.RevokeBySessionIdAsync(
                sessionId, endedBy, TokenRevocationReasons.SingleLogout, CancellationToken.None),
            idpSessionId, userId);

        _blacklistService.BlacklistSession(sessionId.ToString(), AccessTokenAcceptanceHorizon());
        return rowEnded || tokensRevoked;
    }

    /// <summary>
    /// One end inside a single logout: a failure is logged at Warning and reported as false, so the
    /// other sign-ins still end and the sign-out never fails because of one of them.
    /// </summary>
    private async Task<bool> TryEndAsync(Func<Task> end, Guid idpSessionId, Guid userId)
    {
        try
        {
            await end();
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Single logout of IdP session {IdpSessionId} (user {UserId}) failed to end one sign-in; the others still end",
                idpSessionId, userId);
            return false;
        }
    }
}
