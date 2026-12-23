using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;

namespace Auth.Application.Interfaces;

/// <summary>
/// The single implementation of "kill this user's credentials": session
/// termination with session-id blacklisting and refresh-token revocation.
/// Used by the self-service session screens and by every account deletion
/// flow (deactivation must log the user out everywhere, immediately).
/// </summary>
public interface ICredentialRevocationService
{
    /// <summary>
    /// Terminates the user's active sessions (optionally sparing one), revokes
    /// each terminated session's refresh tokens and blacklists the session ids
    /// so outstanding access tokens are rejected immediately.
    /// </summary>
    /// <param name="userId">The user whose sessions to terminate.</param>
    /// <param name="exceptSessionId">Session to spare (usually the caller's current one), or null for all.</param>
    /// <param name="revokedBy">Actor recorded on the revocations.</param>
    /// <param name="reason">Human-readable reason recorded on the terminations/revocations.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of sessions terminated.</returns>
    Task<int> TerminateSessionsAsync(Guid userId, Guid? exceptSessionId, Guid? revokedBy, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Terminates every active session started from one browser together with that
    /// browser's single sign-on, so it opens no application without a sign-in
    /// (OI-114), with the same refresh-token revocation and session-id blacklisting
    /// as the other paths. The person's other browsers keep theirs.
    ///
    /// This is the sanctioned direction of the cascade. Forgetting a browser may
    /// end its sessions; ending a session must never forget a browser, or an
    /// ordinary sign-out would make the next sign-in look like an intrusion and
    /// send the user a security email about themselves.
    /// </summary>
    /// <param name="userId">The user whose sessions to terminate.</param>
    /// <param name="deviceHash">Signature of the browser whose sessions to end.</param>
    /// <param name="currentSessionId">The session of whoever asks: the single sign-on it came from stays.</param>
    /// <param name="reason">Human-readable reason recorded on the terminations/revocations.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of sessions terminated.</returns>
    Task<int> TerminateSessionsByDeviceAsync(Guid userId, string deviceHash, Guid? currentSessionId, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Brings the user back within <paramref name="maxSessions"/> by killing their
    /// least recently used sessions — ending the rows, revoking each one's refresh
    /// tokens and blacklisting its session id, exactly as the user-initiated paths
    /// do. Ending the row alone would evict nobody: the access token stays valid
    /// until it expires and the refresh token puts the device straight back.
    ///
    /// Called after the new session exists, so the sign-in that triggered the
    /// limit is itself the most recent and always survives.
    /// </summary>
    /// <param name="userId">The user whose sessions to trim.</param>
    /// <param name="maxSessions">How many sessions the user may keep. 0 or less does nothing.</param>
    /// <param name="reason">Reason recorded on the terminations/revocations.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The sessions that were ended, for the caller to report on.</returns>
    Task<IReadOnlyList<UserSession>> EnforceConcurrentSessionLimitAsync(
        Guid userId,
        int maxSessions,
        string reason,
        CancellationToken cancellationToken);

    /// <summary>
    /// Kills exactly one session: ends the row, revokes the refresh tokens
    /// issued under it, and blacklists its id so the access token already in
    /// circulation stops being accepted now rather than at its expiry.
    /// </summary>
    /// <remarks>
    /// Narrower than every other method here on purpose. The callers are the token
    /// exchange reacting to a replayed authorization code, where the thing to
    /// revoke is precisely what that one code produced — not the account, and
    /// not the user's other devices — and a user ending one session from the
    /// session list (X04), so that end gets the same three moves and the same
    /// blacklist horizon as every other.
    /// <para>
    /// Idempotent: a session already ended costs one no-op UPDATE, which is what
    /// keeps a flood of replays cheap.
    /// </para>
    /// </remarks>
    /// <param name="sessionId">The session to kill.</param>
    /// <param name="userId">The session's owner: the row is ended under the owner's lock, and never one
    /// of anyone else.</param>
    /// <param name="revokedBy">Actor recorded on the revocations.</param>
    /// <param name="reason">Human-readable reason recorded on the row.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task TerminateSessionAsync(
        Guid sessionId, Guid userId, Guid? revokedBy, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="TerminateSessionAsync(Guid, Guid, Guid?, string, CancellationToken)"/>, naming who ended
    /// the session as far as its application is concerned (OI-155 PR B2, amendment A-D5). The
    /// overload without it is <see cref="SessionEndOrigin.Elsewhere"/>: the application is told
    /// (back-channel logout). <see cref="SessionEndOrigin.ThisApplication"/> is for the
    /// application's own request, which learns of the end from its answer: its refresh refused,
    /// its token revoked, its own session in its server sign-out, its code exchange that found the
    /// SSO session ended.
    /// </summary>
    Task TerminateSessionAsync(
        Guid sessionId, Guid userId, Guid? revokedBy, string reason, SessionEndOrigin origin, CancellationToken cancellationToken);

    /// <summary>
    /// Tells whoever listens that a path outside this service ended these sessions of a person
    /// (<see cref="SessionsEndedEvent"/>; OI-155 PR B2, owner decision D-B2-5 (a)): the sweeps that
    /// revoke every refresh token at once (sign-out from every device, an account that may no
    /// longer renew, a reused refresh token). Every path of this service already tells it itself.
    /// </summary>
    /// <remarks>
    /// Call it once, after the writes. It runs without the request's cancellation and never
    /// throws: the sessions have ended either way, and only the notice of it can fail (their
    /// applications then learn at their next refresh). Nothing is published for an empty list.
    /// </remarks>
    /// <param name="userId">The person whose sessions ended.</param>
    /// <param name="sessions">The sessions ended, each once, with the application that held each
    /// (null for a platform sign-in).</param>
    /// <param name="origin">Who ended them, for the application that held them.</param>
    /// <param name="triggeredBy">Who asked for the end; null for a system reaction.</param>
    Task NotifySessionsEndedAsync(
        Guid userId, IReadOnlyList<SessionEnded> sessions, SessionEndOrigin origin, Guid? triggeredBy);

    /// <summary>
    /// Kills the sessions of one application, or of one user in it: revokes
    /// their refresh tokens, ends the rows, and blacklists every session id
    /// either step reached, each once, so the application's access tokens
    /// already out stop working now rather than at their expiry.
    /// </summary>
    /// <remarks>
    /// For switching an application off, restricting it to invited users or
    /// deleting it (<paramref name="userId"/> null), and for removing one user's
    /// access to it. Only sessions stamped with
    /// <paramref name="applicationId"/> are touched: platform sessions and other
    /// applications' sessions stay up.
    /// <para>
    /// The rows go first (OI-114): once they have ended nothing can mint a new
    /// access token for these sessions, and their ids are blacklisted. Safe to call
    /// again: a repeat finds no open row and adds nothing. A failure to revoke the
    /// refresh tokens is logged and does not fail the act, which the rows are; the
    /// next call revokes what it left.
    /// </para>
    /// <para>
    /// The ended rows alone are not enough: a session whose row had already ended may
    /// have left a live refresh token, and an access token of it may still be accepted.
    /// The live refresh token names it, so those sessions are blacklisted too.
    /// </para>
    /// </remarks>
    /// <param name="applicationId">The application whose sessions to kill.</param>
    /// <param name="userId">The one user whose sessions to kill, or null for everyone's.</param>
    /// <param name="revokedBy">Actor recorded on the revocations.</param>
    /// <param name="reason">Human-readable reason recorded on the rows and the revocations.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of sessions this call killed: rows it ended, or sessions whose live refresh token it revoked.</returns>
    Task<int> TerminateApplicationSessionsAsync(
        Guid applicationId,
        Guid? userId,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken);

    /// <summary>
    /// Full credential wipe for account deletion/deactivation: terminates every
    /// session, revokes ALL refresh tokens (including session-less ones) and
    /// removes the user's IdP SSO sessions.
    /// </summary>
    /// <param name="userId">The user whose credentials to revoke.</param>
    /// <param name="revokedBy">Actor recorded on the revocations.</param>
    /// <param name="reason">Human-readable reason recorded on the terminations/revocations.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of sessions terminated.</returns>
    Task<int> RevokeAllCredentialsAsync(Guid userId, Guid? revokedBy, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// The credential wipe every "lock the intruder out" path must use: session
    /// termination WITH refresh-token revocation and session-id blacklisting,
    /// plus revocation of the IdP SSO sessions — optionally sparing the caller's
    /// own session and browser.
    /// </summary>
    /// <remarks>
    /// Ending a <c>UserSessions</c> row stops its refreshes (OI-114) and nothing
    /// else. Access tokens already issued stay valid until they expire unless the
    /// session id is blacklisted, the SSO cookie keeps minting authorization codes
    /// until it is revoked in its own table, and the refresh tokens left in the
    /// database say nothing of their end until they are revoked.
    /// <para>
    /// Session-less refresh tokens (legacy/device flows) are swept only when
    /// nothing is spared — the blanket revocation that reaches them would also
    /// kill the spared session's token.
    /// </para>
    /// <para>
    /// The rows and the browsers' single sign-on end in one transaction, and that is
    /// the act: if it fails nothing has changed and the caller hears it, and nothing
    /// after it can fail it (a step that fails is one line at Error).
    /// </para>
    /// </remarks>
    /// <param name="userId">The user whose credentials to revoke.</param>
    /// <param name="exceptSessionId">Session to spare (the caller's current one), or null for all.</param>
    /// <param name="exceptIdpSessionToken">
    /// The caller's own SSO cookie value, spared so the browser they are acting
    /// from stays signed in. Pass the PLAIN cookie token — hashing it to match
    /// storage happens inside, so no caller has to know how sessions are keyed.
    /// Null or empty spares nothing.
    /// </param>
    /// <param name="revokedBy">Actor recorded on the revocations.</param>
    /// <param name="reason">Human-readable reason recorded on the terminations/revocations.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of sessions terminated.</returns>
    Task<int> RevokeCredentialsAsync(
        Guid userId,
        Guid? exceptSessionId,
        string? exceptIdpSessionToken,
        Guid? revokedBy,
        string reason,
        CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="RevokeCredentialsAsync"/> for an act that already ended the session rows and the browsers'
    /// single sign-on in the transaction that replaced or removed the password (OI-114): what is left of the
    /// wipe, after that commit.
    /// </summary>
    /// <remarks>
    /// No refresh of those sessions is answered from that commit on, and no browser that ended is still signed in.
    /// What a failure here leaves are access tokens until they expire. It takes no token a client can cancel.
    /// </remarks>
    /// <param name="userId">The user whose credentials to revoke.</param>
    /// <param name="ended">The sessions the act ended, as its statement returned them.</param>
    /// <param name="exceptSessionId">The session the act spared, or null when it spared none.</param>
    /// <param name="exceptIdpSessionToken">As in <see cref="RevokeCredentialsAsync"/>.</param>
    /// <param name="revokedBy">Actor recorded on the revocations.</param>
    /// <param name="reason">Human-readable reason recorded on the revocations.</param>
    /// <returns>The number of sessions in <paramref name="ended"/>.</returns>
    Task<int> RevokeCredentialsAfterEndingAsync(
        Guid userId,
        IReadOnlyList<UserSession> ended,
        Guid? exceptSessionId,
        string? exceptIdpSessionToken,
        Guid? revokedBy,
        string reason);

    /// <summary>
    /// Revokes the user's IdP SSO sessions alone, sparing the caller's own
    /// browser when its cookie value is supplied.
    /// </summary>
    /// <remarks>
    /// For the paths that deliberately leave application sessions alone but must
    /// still end single sign-on — password reset with session preservation
    /// configured, where keeping the user's app sessions is a usability choice
    /// but keeping an SSO cookie that predates the reset is not.
    /// </remarks>
    /// <param name="userId">The user whose SSO sessions to revoke.</param>
    /// <param name="exceptIdpSessionToken">The plain SSO cookie value to spare, or null for all.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of SSO sessions revoked.</returns>
    Task<int> RevokeIdpSessionsAsync(
        Guid userId,
        string? exceptIdpSessionToken,
        CancellationToken cancellationToken);

    /// <summary>
    /// Revokes exactly the SSO session whose cookie value is given — the one the
    /// signing-out browser holds. No-op for a null, empty or unknown value; an
    /// already revoked one is not written again.
    /// </summary>
    /// <remarks>
    /// A sign-out in that browser. With single logout on (OI-155), every sign-in
    /// born from that session then ends too, whether or not the session was still
    /// live, and also when a read already revoked it as idle
    /// (<see cref="EndSignInsBornFromIdpSessionAsync"/>). Once a cookie value is
    /// given, nothing here takes the caller's token: a client that disconnects does
    /// not leave the sign-out half done.
    /// </remarks>
    /// <param name="idpSessionToken">The PLAIN SSO cookie value; hashing happens inside.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task RevokeIdpSessionAsync(string? idpSessionToken, CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="RevokeIdpSessionAsync(string?, CancellationToken)"/> for a sign-out by a known,
    /// signed-in user: the browser's SSO session ends as there, but the sign-ins born from it end
    /// only when it is that user's own. A tab left open by one person in a browser that now holds
    /// another person's cookie must not sign the other person out of their applications.
    /// </summary>
    /// <param name="idpSessionToken">The PLAIN SSO cookie value; hashing happens inside.</param>
    /// <param name="signedInUserId">The user who is signing out.</param>
    /// <param name="cancellationToken">Not used once a cookie value is given, as the overload.</param>
    Task RevokeIdpSessionAsync(string? idpSessionToken, Guid signedInUserId, CancellationToken cancellationToken);

    /// <summary>
    /// Revokes exactly the SSO session with this id: the one a server-side application's refresh
    /// token is linked to, when that application signs the person out from its server (OI-183),
    /// where no browser cookie reaches. No-op for an unknown, revoked, expired or idle session (an
    /// idle one is ended by the read, as everywhere). The other sign-ins born with it are the
    /// caller's to end, after its own application's session
    /// (<see cref="EndSignInsBornFromIdpSessionAsync"/>, OI-155); with single logout off, the
    /// platform's own end at their next refresh, as after any end of the session.
    /// </summary>
    /// <param name="idpSessionId">The session's id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// True only when the session still signed its browser in and this call ended it. False says
    /// nothing about the browser, which may hold a newer session.
    /// </returns>
    Task<bool> RevokeIdpSessionByIdAsync(Guid idpSessionId, CancellationToken cancellationToken);

    /// <summary>
    /// A first-party app's sign-out that no longer holds its refresh cookie (OI-155): once the
    /// browser's SSO session went idle, the app's own refresh was refused, and that refusal deleted
    /// the cookie. The SSO session the browser's cookie names still ends, live or already revoked,
    /// with the sign-ins born from it, but only for the person the app's session belonged to:
    /// <paramref name="sessionId"/> (the app's own session, from its access token) must be a
    /// session row of that SSO session's user. Another person's row, an unknown one, or a cookie
    /// that names nothing ends nothing. With single logout off, nothing is looked up. Never takes
    /// the caller's cancellation.
    /// </summary>
    /// <param name="idpSessionToken">The PLAIN SSO cookie value; hashing happens inside.</param>
    /// <param name="sessionId">The session the signing-out app names as its own.</param>
    /// <returns>True when the SSO session was that person's and was ended, so its cookie can go.</returns>
    Task<bool> RevokeIdpSessionOfSessionOwnerAsync(string? idpSessionToken, Guid sessionId);

    /// <summary>
    /// Ends the SSO session a new sign-in in the same browser replaces (OI-154).
    /// When the new sign-in is the same person's and the old session still signs
    /// the browser in, that person's live refresh chains born from it move onto
    /// <paramref name="replacementIdpSessionId"/> first, so their refreshes keep
    /// counting as use and a platform app's own sign-in survives its owner signing
    /// in again. Another person's chains, and the chains of a session already idle
    /// or past its maximum, stay where they are and end with the old session. No-op for a null, empty,
    /// unknown or already revoked value, like <see cref="RevokeIdpSessionAsync"/>.
    /// </summary>
    /// <remarks>
    /// With single logout on (OI-155), two things change, and both reach an old
    /// session that a read already revoked as idle. Another person's sign-in
    /// ends the previous person's sign-ins born from the old session, live or not
    /// (<see cref="EndSignInsBornFromIdpSessionAsync"/>). And, only while
    /// <c>IdentityProvider:ApplicationSessionsEndWithSsoSession</c> is off, the same
    /// person's APPLICATION chains move whatever the old session's state, revoked by
    /// an idle read included; their platform app's own chains still move only from a
    /// live one. With that switch on (the tree model, D-155-9), nothing moves from a
    /// session that no longer signs the browser in: an application's chain ends with
    /// it at its next refresh, as a platform app's own does.
    /// A sign-in whose person is unknown ends nothing beyond the old session.
    /// </remarks>
    /// <param name="previousIdpSessionToken">The PLAIN cookie value of the replaced session.</param>
    /// <param name="signedInUserId">The user the new sign-in is for, if known.</param>
    /// <param name="replacementIdpSessionId">The session the new sign-in minted, if it minted one.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task ReplaceIdpSessionAsync(
        string? previousIdpSessionToken,
        Guid? signedInUserId,
        Guid? replacementIdpSessionId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Single logout (OI-155): ends every sign-in of the user born from one IdP session, the one
    /// an explicit end in its browser just ended. Each session found gets the three moves of
    /// <see cref="TerminateSessionAsync"/> (refresh tokens revoked, row ended, session id
    /// blacklisted); a token issued without a session is revoked alone. Applications' chains and
    /// the platform apps' own alike.
    /// </summary>
    /// <remarks>
    /// Called only for explicit ends (a sign-out, another person's sign-in), never for an idle or
    /// lifetime end, which nothing recorded tells from a sign-out: the sign-ins born from a session
    /// that ended that way end at their next refresh instead, while
    /// <c>IdentityProvider:ApplicationSessionsEndWithSsoSession</c> is on (D-155-9). Ends nothing and
    /// returns an empty list while <c>IdentityProvider:SingleLogoutEnabled</c> is off.
    /// <para>
    /// Best effort and never cancelled (hence no token parameter): a sign-out once started is never
    /// left half done by a client that disconnects. A failure ending one
    /// session is logged and the others still end, and nothing here throws, so a sign-out never
    /// fails because of it. The read is repeated after each pass until it finds nothing new, so a
    /// refresh rotating a token while the pass runs cannot leave its replacement live.
    /// </para>
    /// <para>
    /// Raises <c>SingleLogoutCompletedEvent</c> once when anything ended.
    /// </para>
    /// </remarks>
    /// <param name="userId">The user the IdP session belongs to.</param>
    /// <param name="idpSessionId">The IdP session that was ended.</param>
    /// <param name="trigger">What ended it, one of <c>SingleLogoutTriggers</c>.</param>
    /// <param name="endedBy">The account that caused it, recorded on the revocations and the audit row.</param>
    /// <returns>The sign-ins this call ended, each once.</returns>
    Task<IReadOnlyList<EndedSignIn>> EndSignInsBornFromIdpSessionAsync(
        Guid userId,
        Guid idpSessionId,
        string trigger,
        Guid? endedBy);
}
