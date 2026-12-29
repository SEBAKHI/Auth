using Auth.Application.Common;
using Auth.Application.Interfaces;
using Auth.Application.Configuration;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;
using Auth.Domain.Enums;

namespace Auth.Application.Features.Authentication.Logout;

/// <summary>
/// Handler for the logout command.
/// </summary>
public class LogoutCommandHandler : IRequestHandler<LogoutCommand, ErrorOr<Success>>
{
    private readonly IRefreshTokenRepository _refreshTokenRepository;
    private readonly ITokenBlacklistService _tokenBlacklistService;
    private readonly ICredentialHasher _credentialHasher;
    private readonly IJwtTokenService _jwtTokenService;
    private readonly ICredentialRevocationService _credentialRevocation;
    private readonly IPublisher _publisher;
    private readonly JwtSettings _jwtSettings;
    private readonly ILogger<LogoutCommandHandler> _logger;

    public LogoutCommandHandler(
        IRefreshTokenRepository refreshTokenRepository,
        ITokenBlacklistService tokenBlacklistService,
        ICredentialHasher credentialHasher,
        IJwtTokenService jwtTokenService,
        ICredentialRevocationService credentialRevocation,
        IPublisher publisher,
        IOptionsSnapshot<JwtSettings> jwtSettings,
        ILogger<LogoutCommandHandler> logger)
    {
        _refreshTokenRepository = refreshTokenRepository;
        _tokenBlacklistService = tokenBlacklistService;
        _credentialHasher = credentialHasher;
        _jwtTokenService = jwtTokenService;
        _credentialRevocation = credentialRevocation;
        _publisher = publisher;
        _jwtSettings = jwtSettings.Value;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(LogoutCommand request, CancellationToken cancellationToken)
    {
        // The sessions the sweep below ended, told to their applications once this sign-out's
        // writes are done (back-channel logout, OI-155 PR B2, D-B2-5 (a)).
        IReadOnlyList<SessionEnded> endedEverywhere = [];

        if (request.LogoutAllDevices)
        {
            // The act: every session of the user, every token and every browser's single
            // sign-on, in one transaction. If it fails nothing has changed, the caller hears
            // it, and a second press starts again.
            var revoked = await _refreshTokenRepository.RevokeAllWithBrowsersAsync(
                request.UserId,
                exceptIdpSession: null,
                request.UserId, // revokedBy - user initiated
                "User initiated logout from all devices",
                cancellationToken);
            endedEverywhere = revoked.Sessions;

            // Only after it (OI-114): the instant refuses what was issued before it, and until
            // the sessions had ended one of them could still be answered with a newer token.
            await AfterCommit.RunAsync(
                _logger, request.UserId, "reject every access token issued until now", () =>
                {
                    _tokenBlacklistService.BlacklistAllUserTokens(request.UserId, DateTime.UtcNow);
                    return Task.CompletedTask;
                });

            _logger.LogInformation("User {UserId} logged out from all devices", request.UserId);
        }
        else if (!string.IsNullOrEmpty(request.RefreshToken))
        {
            // Look the token up by every fingerprint it may be stored under. Without the request's token, as from here on
            // nothing must stop a sign-out the person asked for (OI-155): a cancellation here
            // would skip the two endings below.
            var candidates = _credentialHasher.Candidates(CredentialPurpose.RefreshToken, request.RefreshToken);
            var token = await _refreshTokenRepository.GetByTokenHashAsync(candidates, CancellationToken.None);

            if (token != null && !token.IsRevoked)
            {
                token.Revoke(request.UserId, "User initiated logout");
                await _refreshTokenRepository.UpdateAsync(token, CancellationToken.None);

                _logger.LogInformation("User {UserId} logged out from single device", request.UserId);
            }
        }
        else
        {
            // No specific token provided, just acknowledge the logout
            _logger.LogInformation("User {UserId} logout acknowledged (no token to revoke)", request.UserId);
        }

        if (!request.LogoutAllDevices)
        {
            // The act of a sign-out from one device (OI-184): its session, then this browser's
            // single sign-on, so that future authorize requests require a fresh interactive
            // login. If either cannot be ended the caller hears it, and no sign-out is recorded.
            // The same token can ask again while the session has not ended. After that it is
            // refused, and the browser's cookies end what is left (LogoutWithRefreshCookie).
            if (request.SessionId.HasValue)
            {
                // Not TerminateAsync. Ending the row stops the session renewing and
                // does nothing else, and the branch above only revokes a refresh
                // token when the client bothered to send one — the console does not.
                // This ends the row, revokes the refresh tokens bound to that session
                // whether or not the client sent one, and blacklists the sid, so the
                // access token dies now and not in fifteen minutes.
                await _credentialRevocation.TerminateSessionAsync(
                    request.SessionId.Value, request.UserId, request.UserId, "logout", cancellationToken);
            }

            // The signed-in user, so that a console tab left open by someone else does not
            // end the applications of the person whose cookie the browser now holds.
            await _credentialRevocation.RevokeIdpSessionAsync(
                request.IdpSessionToken, request.UserId, cancellationToken);

            // Only after both: refused by its own id earlier, the token could not ask again for
            // a session that has not ended.
            await AfterCommit.RunAsync(_logger, request.UserId, "reject the access token of this device", () =>
            {
                BlacklistAccessToken(request.AccessToken, request.UserId);
                return Task.CompletedTask;
            });
        }

        // Never throws. The single-device branch tells its session through TerminateSessionAsync.
        await _credentialRevocation.NotifySessionsEndedAsync(
            request.UserId, endedEverywhere, SessionEndOrigin.Elsewhere, triggeredBy: request.UserId);

        await AfterCommit.RunAsync(_logger, request.UserId, "record the sign-out", () =>
            _publisher.Publish(
                new UserLoggedOutEvent(request.UserId, request.LogoutAllDevices),
                CancellationToken.None));

        return Result.Success;
    }

    private void BlacklistAccessToken(string? accessToken, Guid userId)
    {
        if (string.IsNullOrEmpty(accessToken))
        {
            return;
        }

        var jti = _jwtTokenService.GetTokenId(accessToken);
        if (!string.IsNullOrEmpty(jti))
        {
            // Calculate when this token expires
            var expiresAt = _jwtTokenService.GetTokenExpiry(accessToken)
                            ?? DateTime.UtcNow.Add(_jwtSettings.AccessTokenLifetime);

            _tokenBlacklistService.BlacklistToken(jti, expiresAt);
            _logger.LogDebug("Blacklisted access token with JTI {Jti} for user {UserId}", jti, userId);
        }
    }
}
