using System.Security.Claims;
using System.Text.RegularExpressions;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Validators.Rules;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AppEntity = Auth.Domain.Entities.Application;

namespace Auth.Application.Features.Authentication.TokenExchange;

/// <summary>
/// Issues the token-exchange grant's token (RFC 8693, OI-293): for the person behind a live access
/// token of the actor application, a token for a target application that opened itself to the
/// actor, carrying that person's own authority in the target and naming the actor in <c>act</c>.
/// </summary>
/// <remarks>
/// <para>
/// Each step passes or refuses with one code, in this order, and no refusal issues anything:
/// </para>
/// <list type="number">
/// <item>The client authenticates with a key of purpose <see cref="MachineKeyPurpose.Delegation"/>
/// (<c>Auth.InvalidClient</c>). First, so the endpoint checks no token for an anonymous caller.</item>
/// <item>The form: a subject token (<c>Auth.TokenRequired</c>); access-token types only and no
/// actor token (<c>Auth.UnsupportedTokenType</c>); exactly one <c>audience</c> and no
/// <c>resource</c> (<c>Auth.InvalidTarget</c>); no <c>scope</c> (<c>Auth.InvalidScope</c>).</item>
/// <item>The subject token is a live application access token (the userinfo scheme's own
/// validation), issued to the actor, never itself exchanged (no <c>act</c>: no chain), reached
/// by no revocation, of a session of the actor's that is still active, of a person who may still
/// be issued credentials (<c>Auth.InvalidToken</c>).</item>
/// <item>The person agreed, on the consent page, that the actor acts for them, through any of its
/// program addresses (<c>Auth.DelegationConsentRequired</c>, OI-293 P5, owner decision Q10 (2)): a
/// session does not record the address it was signed in through. Before any read of the target,
/// so the answer says nothing about which applications exist or are open.</item>
/// <item>The target exists, is active, is not the actor, is neither the platform audience nor the
/// machine audience; it is open to the actor; the person is entitled to it. One code for the
/// three (<c>Auth.InvalidTarget</c>), so the answer tells nobody which applications exist, which
/// are open, or who may use them.</item>
/// <item>What the target demands of a session: two steps (<c>Application.TwoFactorRequired</c>
/// under <c>Enforce</c>, a log line under <c>Monitor</c>, as both user grants), and no
/// re-authentication window (<c>Auth.ReauthenticationRequired</c>, owner decision Q6 (a): a
/// delegated token never proves how recently the person signed in). Only after the three
/// target checks, so they tell nothing to an actor that is not paired.</item>
/// </list>
/// <para>
/// The token lives <see cref="TokenExchangeGrant.MaxTokenLifetime"/> at most, and never past
/// the subject token. No refresh token, no session row: the person's session in the actor stays
/// the one session (<c>sid</c>), so ending it ends what was exchanged from it within that time.
/// Nothing is logged of the subject token, the assertion or the issued token.
/// </para>
/// </remarks>
public sealed class TokenExchangeCommandHandler
    : IRequestHandler<TokenExchangeCommand, ErrorOr<TokenExchangeResponse>>
{
    private static readonly Regex CodeShape = new(
        SharedValidationRules.CodePattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>The least an issued token may live: under it, nothing is issued.</summary>
    private static readonly TimeSpan MinimumLifetime = TimeSpan.FromSeconds(1);

    private readonly IClientAuthenticator _authenticator;
    private readonly IApplicationAccessTokenValidator _subjectTokens;
    private readonly IAccessTokenRevocationCheck _revocation;
    private readonly IUserSessionRepository _sessions;
    private readonly IUserRepository _users;
    private readonly IApplicationRepository _applications;
    private readonly IApplicationDelegationGrantRepository _pairs;
    private readonly IDelegationConsentRepository _consents;
    private readonly IApplicationAccessRepository _access;
    private readonly IDefaultMemberRoleGranter _defaultMemberRole;
    private readonly ITokenClaimsResolver _claims;
    private readonly IJwtTokenService _tokens;
    private readonly IPublisher _publisher;
    private readonly IdentityProviderSettings _idpSettings;
    private readonly JwtSettings _jwtSettings;
    private readonly TimeProvider _clock;
    private readonly ILogger<TokenExchangeCommandHandler> _logger;

    public TokenExchangeCommandHandler(
        IClientAuthenticator authenticator,
        IApplicationAccessTokenValidator subjectTokens,
        IAccessTokenRevocationCheck revocation,
        IUserSessionRepository sessions,
        IUserRepository users,
        IApplicationRepository applications,
        IApplicationDelegationGrantRepository pairs,
        IDelegationConsentRepository consents,
        IApplicationAccessRepository access,
        IDefaultMemberRoleGranter defaultMemberRole,
        ITokenClaimsResolver claims,
        IJwtTokenService tokens,
        IPublisher publisher,
        IOptionsSnapshot<IdentityProviderSettings> idpSettings,
        IOptionsSnapshot<JwtSettings> jwtSettings,
        TimeProvider clock,
        ILogger<TokenExchangeCommandHandler> logger)
    {
        _authenticator = authenticator;
        _subjectTokens = subjectTokens;
        _revocation = revocation;
        _sessions = sessions;
        _users = users;
        _applications = applications;
        _pairs = pairs;
        _consents = consents;
        _access = access;
        _defaultMemberRole = defaultMemberRole;
        _claims = claims;
        _tokens = tokens;
        _publisher = publisher;
        _idpSettings = idpSettings.Value;
        _jwtSettings = jwtSettings.Value;
        _clock = clock;
        _logger = logger;
    }

    public async Task<ErrorOr<TokenExchangeResponse>> Handle(
        TokenExchangeCommand request,
        CancellationToken cancellationToken)
    {
        // Step 2: the actor. Its own refusals are logged by the authenticator.
        var authenticated = await _authenticator.AuthenticateAsync(
            new ClientAssertionRequest(request.ClientAssertionType, request.ClientAssertion, request.ClientId, request.IpAddress),
            MachineKeyPurpose.Delegation,
            cancellationToken);
        if (authenticated.IsError)
        {
            return authenticated.Errors;
        }

        var actor = authenticated.Value;

        // Step 3: the form.
        if (FormRefusal(request) is { } formRefusal)
        {
            return Refuse(formRefusal, "the form", actor, request);
        }

        // Steps 4 to 9: the subject token, and the session and person behind it.
        var subject = await SubjectAsync(request, actor, cancellationToken);
        if (subject.IsError)
        {
            return subject.Errors;
        }

        var (claims, session, user, subjectExpiresAt) = subject.Value;

        // After step 9, before step 10: the person agreed that the actor acts for them (OI-293 P5).
        // A person signed in before the application held a delegation key never saw the consent
        // page: they are not acted for, and nobody is signed out, until they sign in to the actor
        // again and agree (owner decision Q10 (2)). Any program address of the actor counts, since
        // a session does not record the one it was signed in through. No target is read first, so
        // the answer tells nothing about applications.
        if (!await _consents.ExistsForAnyOriginAsync(user.Id, actor.ApplicationId, cancellationToken))
        {
            _logger.LogInformation(
                "Token exchange refused ({Code}): user {UserId} has not agreed that application {ActorApplicationId} acts for them",
                AuthErrors.DelegationConsentRequired.Code, user.Id, actor.ApplicationId);
            return AuthErrors.DelegationConsentRequired;
        }

        // Steps 10 to 12: the target, its opening to the actor, the person's access to it. The
        // opening carries the pair's rate limit (OI-309), which the issued token names.
        var opened = await TargetAsync(request, actor, user, cancellationToken);
        if (opened.IsError)
        {
            return opened.Errors;
        }

        var (target, requestsPerMinutePerPerson) = opened.Value;

        // Step 13: what the target demands of the session.
        if (RefuseTargetDemands(target, session, actor, request) is { } demandRefusal)
        {
            return demandRefusal;
        }

        // The person enters the target here (OI-293 P3): after the target's own refusals, before
        // their authority in it is read, so the token already carries the default role. Never
        // fails the exchange. A subject token that runs out during the reads below still refuses
        // after it: the person is entitled, and receives the role at their next entry anyway.
        await _defaultMemberRole.GrantOnEntryAsync(target, user.Id, cancellationToken);

        // Steps 14 and 15: the person's own authority in the target, the subject token's scope
        // narrowed to the target's, and the actor named in act.
        var resolved = await _claims.ResolveAsync(user.Id, target.Id, cancellationToken);
        var scope = ScopeSet.FromStored(claims.FindFirst(JwtClaimNames.Scope)?.Value)
            .Intersect(target.AllowedScopes)
            .Value;

        // The expiry is fixed once, now, after every read: the earlier of the subject token's and
        // five minutes from now, so the issued token never outlives the one it came from however
        // long the reads took, and expires_in is measured from the same instant.
        var now = _clock.GetUtcNow();
        var expiresAt = subjectExpiresAt < now + TokenExchangeGrant.MaxTokenLifetime
            ? subjectExpiresAt
            : now + TokenExchangeGrant.MaxTokenLifetime;
        if (expiresAt - now < MinimumLifetime)
        {
            return Refuse(AuthErrors.InvalidToken, "the subject token ran out during the exchange", actor, request, target.Id);
        }

        var accessToken = _tokens.GenerateDelegatedAccessToken(
            user,
            resolved,
            session.Id,
            target.Code,
            scope,
            actor.ApplicationCode,
            expiresAt.UtcDateTime,
            requestsPerMinutePerPerson);

        _logger.LogInformation(
            "Token exchanged: application {ActorApplicationId} acts for user {UserId} (session {SessionId}) in application {TargetApplicationId}",
            actor.ApplicationId, user.Id, session.Id, target.Id);

        // Step 16: the audit keeps the first of each session and target. Nothing was stored, and
        // the token is issued: a client gone now must not cancel the side effect.
        await _publisher.Publish(
            new TokenExchangedEvent(
                Guid.NewGuid(),
                user.Id,
                session.Id,
                actor.ApplicationId,
                actor.ApplicationCode,
                target.Id,
                target.Code,
                request.IpAddress,
                _clock.GetUtcNow()),
            CancellationToken.None);

        // Step 17.
        return new TokenExchangeResponse
        {
            AccessToken = accessToken,
            ExpiresIn = (int)Math.Floor((expiresAt - now).TotalSeconds),
            Scope = scope
        };
    }

    /// <summary>
    /// Step 3: the refusal of a form this grant does not take, or null. Only an access token is
    /// exchanged, for an access token; the acting party is the client that authenticated, never an
    /// actor token; the target is named once, by <c>audience</c>; the scope is the subject token's.
    /// </summary>
    internal static Error? FormRefusal(TokenExchangeCommand request)
    {
        if (string.IsNullOrEmpty(request.SubjectToken))
        {
            return AuthErrors.TokenRequired;
        }

        if (!string.Equals(request.SubjectTokenType, TokenExchangeGrant.AccessTokenType, StringComparison.Ordinal)
            || (request.RequestedTokenType is not null
                && !string.Equals(request.RequestedTokenType, TokenExchangeGrant.AccessTokenType, StringComparison.Ordinal))
            || request.ActorToken is not null
            || request.ActorTokenType is not null)
        {
            return AuthErrors.UnsupportedTokenType;
        }

        if (string.IsNullOrEmpty(request.Audience) || request.AudienceRepeated || request.Resource is not null)
        {
            return AuthErrors.InvalidTarget;
        }

        return string.IsNullOrWhiteSpace(request.Scope) ? null : AuthErrors.InvalidScope;
    }

    /// <summary>
    /// Steps 4 to 9: the subject token's claims, its session row, the person, and when the subject
    /// token expires; or <c>Auth.InvalidToken</c>.
    /// </summary>
    private async Task<ErrorOr<(ClaimsPrincipal Claims, UserSession Session, User User, DateTimeOffset ExpiresAt)>> SubjectAsync(
        TokenExchangeCommand request,
        AuthenticatedClient actor,
        CancellationToken cancellationToken)
    {
        // Step 4: an application access token this server issued, still within its lifetime.
        var validated = await _subjectTokens.ValidateAsync(request.SubjectToken!);
        if (validated.IsError)
        {
            return Refuse(AuthErrors.InvalidToken, "the subject token does not validate", actor, request);
        }

        var claims = validated.Value;
        var expiresAt = TimeLeftIn(claims);
        if (expiresAt is null)
        {
            return Refuse(AuthErrors.InvalidToken, "the subject token has no time left", actor, request);
        }

        // Step 5: issued to the actor (plan §6 case 2). Codes compare as the server stores them.
        var audience = claims.FindFirst(JwtClaimNames.Audience)?.Value;
        if (audience is null
            || !string.Equals(audience.ToUpperInvariant(), actor.ApplicationCode.ToUpperInvariant(), StringComparison.Ordinal))
        {
            return Refuse(AuthErrors.InvalidToken, "the subject token was issued to another application", actor, request);
        }

        // Step 6: never a token that was itself exchanged (plan §6 case 8): no chain of actors.
        if (claims.FindFirst(JwtClaimNames.Act) is not null)
        {
            return Refuse(AuthErrors.InvalidToken, "the subject token was itself exchanged", actor, request);
        }

        // Step 7: the revocations this platform's own API and introspection apply.
        if (_revocation.Check(claims) is not AccessTokenRevocation.None)
        {
            return Refuse(AuthErrors.InvalidToken, "the subject token is revoked", actor, request);
        }

        // Step 8: its session, in the actor, still standing.
        if (!Guid.TryParse(claims.FindFirst(JwtClaimNames.Subject)?.Value, out var userId)
            || !Guid.TryParse(claims.FindFirst(JwtClaimNames.Sid)?.Value, out var sessionId))
        {
            return Refuse(AuthErrors.InvalidToken, "the subject token names no person or no session", actor, request);
        }

        var session = await _sessions.GetByIdAsync(sessionId, cancellationToken);
        if (session is null
            || session.UserId != userId
            || session.ApplicationId != actor.ApplicationId
            || session.TerminatedAt is not null
            || !session.IsValid())
        {
            return Refuse(AuthErrors.InvalidToken, "the subject token's session is not an active session of the actor", actor, request);
        }

        // Step 9: the person, who may still be issued credentials.
        var user = await _users.GetByIdAsync(userId, cancellationToken);
        if (user is null || user.IsDeleted || !user.CanRenewCredentials())
        {
            return Refuse(AuthErrors.InvalidToken, "the person may not be issued credentials", actor, request);
        }

        return (claims, session, user, expiresAt.Value);
    }

    /// <summary>
    /// The subject token's <c>exp</c>, or null when it has less than <see cref="MinimumLifetime"/>
    /// left: the validator's clock skew accepts a token just past its expiry, and nothing is issued
    /// from one.
    /// </summary>
    private DateTimeOffset? TimeLeftIn(ClaimsPrincipal claims)
    {
        if (!long.TryParse(claims.FindFirst(JwtClaimNames.Expiration)?.Value, out var expiresAtUnix))
        {
            return null;
        }

        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(expiresAtUnix);
        return expiresAt - _clock.GetUtcNow() >= MinimumLifetime ? expiresAt : null;
    }

    /// <summary>
    /// Steps 10 to 12: the target application with the rate limit of its opening to the actor
    /// (OI-309), or <c>Auth.InvalidTarget</c> for any of the three, so the answer tells an actor
    /// nothing about applications it may not act in.
    /// </summary>
    private async Task<ErrorOr<(AppEntity Target, int? RequestsPerMinutePerPerson)>> TargetAsync(
        TokenExchangeCommand request,
        AuthenticatedClient actor,
        User user,
        CancellationToken cancellationToken)
    {
        // Step 10. A value no code can be is refused before any read.
        var audience = request.Audience!;
        var target = audience.Length <= SharedValidationRules.CodeMaxLength && CodeShape.IsMatch(audience)
            ? await _applications.GetByCodeAsync(audience, cancellationToken)
            : null;
        if (target is null || !target.IsActive || target.IsDeleted)
        {
            return Refuse(AuthErrors.InvalidTarget, "no active application has the audience's code", actor, request);
        }

        if (target.Id == actor.ApplicationId)
        {
            return Refuse(AuthErrors.InvalidTarget, "the audience is the actor itself", actor, request, target.Id);
        }

        // Never a token the platform's own API, or a machine endpoint, would take: a deployment
        // may set a code-shaped platform audience, and an application may hold that code. Both
        // the audience the platform validates now (the startup value, which the token service
        // mints with) and a saved one that a restart will apply.
        if (string.Equals(target.Code, _tokens.PlatformAudience, StringComparison.OrdinalIgnoreCase)
            || string.Equals(target.Code, _jwtSettings.Audience, StringComparison.OrdinalIgnoreCase)
            || string.Equals(target.Code, MachineClients.Audience, StringComparison.OrdinalIgnoreCase))
        {
            return Refuse(AuthErrors.InvalidTarget, "the audience is the platform's or the machine audience", actor, request, target.Id);
        }

        // Step 11. The pair row says nothing else (its repository says so): steps 2, 10 and 13
        // are what make it safe to read alone. One read returns the opening and its rate limit.
        var pair = await _pairs.FindOpenPairAsync(target.Id, actor.ApplicationId, cancellationToken);
        if (pair is null)
        {
            return Refuse(AuthErrors.InvalidTarget, "the target is not open to the actor", actor, request, target.Id);
        }

        // Step 12.
        if (!await _access.IsUserEntitledAsync(user.Id, target.Id, cancellationToken))
        {
            return Refuse(AuthErrors.InvalidTarget, "the person is not entitled to the target", actor, request, target.Id);
        }

        return (target, pair.RequestsPerMinutePerPerson);
    }

    /// <summary>
    /// Step 13: the refusal of a session the target does not admit, or null. Two steps as both
    /// user grants decide it, from what the person's session in the actor proved; and no
    /// re-authentication window, the only guard for a window set after the pair was opened.
    /// </summary>
    private Error? RefuseTargetDemands(
        AppEntity target,
        UserSession session,
        AuthenticatedClient actor,
        TokenExchangeCommand request)
    {
        if (!target.AdmitsSessionThatProved(session.Methods))
        {
            if (_idpSettings.ApplicationMfaEnforcementInForce == ApplicationMfaEnforcementMode.Enforce)
            {
                _logger.LogWarning(
                    "{EventCode}: client {ClientId} requires two-step verification; the session {SessionId} of user {UserId} was refused at {Path}",
                    AppMfaSignalCodes.Refused, target.Code, session.Id, session.UserId, "token-exchange");
                return ApplicationErrors.TwoFactorRequired;
            }

            _logger.LogInformation(
                "{EventCode}: client {ClientId} requires two-step verification; the session {SessionId} of user {UserId} would be refused at {Path}",
                AppMfaSignalCodes.WouldRequire, target.Code, session.Id, session.UserId, "token-exchange");
        }

        return target.ReauthenticationMaxAgeMinutes is not null
            ? Refuse(AuthErrors.ReauthenticationRequired, "the target demands a recent sign-in", actor, request, target.Id)
            : null;
    }

    private Error Refuse(
        Error error,
        string reason,
        AuthenticatedClient actor,
        TokenExchangeCommand request,
        Guid? targetApplicationId = null)
    {
        // Identifiers only: never the subject token, the assertion, or the audience as sent.
        _logger.LogWarning(
            "Token exchange refused ({Code}): {Reason}. Actor application {ActorApplicationId}, key {Kid}, target {TargetApplicationId}. IP: {IpAddress}",
            error.Code, reason, actor.ApplicationId, actor.Kid, targetApplicationId, request.IpAddress);
        return error;
    }
}
