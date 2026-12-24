using Auth.Application.Common;
using Auth.Application.Interfaces;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Passkeys.Common;
using Auth.Application.Validators;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Errors;
using Auth.Domain.ValueObjects;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Authentication.ChangePassword;

/// <summary>
/// Handler for the change password command.
/// </summary>
/// <remarks>
/// The current password goes through the sign-in's own door (<see cref="PasswordDoor"/>): a wrong
/// one is counted in the same count, and the same locks and per-address limit refuse the change
/// before anything is hashed.
/// </remarks>
public class ChangePasswordCommandHandler : IRequestHandler<ChangePasswordCommand, ErrorOr<Success>>
{
    private const string EndReason = "Password changed";

    private readonly IUserRepository _userRepository;
    private readonly IPasswordHistoryRepository _passwordHistoryRepository;
    private readonly ICredentialRevocationService _credentialRevocation;
    private readonly PasswordDoor _passwordDoor;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ICredentialHasher _credentialHasher;
    private readonly PasswordValidator _passwordValidator;
    private readonly IPasswordBreachEvaluator _breachEvaluator;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly IAccountLockout _accountLockout;
    private readonly PasswordSettings _passwordSettings;
    private readonly SessionSettings _sessionSettings;
    private readonly RecentPasskeyRevocation _recentPasskeys;
    private readonly ILogger<ChangePasswordCommandHandler> _logger;

    public ChangePasswordCommandHandler(
        IUserRepository userRepository,
        IPasswordHistoryRepository passwordHistoryRepository,
        ICredentialRevocationService credentialRevocation,
        PasswordDoor passwordDoor,
        IPasswordHasher passwordHasher,
        ICredentialHasher credentialHasher,
        PasswordValidator passwordValidator,
        IPasswordBreachEvaluator breachEvaluator,
        IDomainEventDispatcher eventDispatcher,
        IAccountLockout accountLockout,
        IOptionsSnapshot<PasswordSettings> passwordSettings,
        IOptionsSnapshot<SessionSettings> sessionSettings,
        RecentPasskeyRevocation recentPasskeys,
        ILogger<ChangePasswordCommandHandler> logger)
    {
        _recentPasskeys = recentPasskeys;
        _userRepository = userRepository;
        _passwordHistoryRepository = passwordHistoryRepository;
        _credentialRevocation = credentialRevocation;
        _passwordDoor = passwordDoor;
        _passwordHasher = passwordHasher;
        _credentialHasher = credentialHasher;
        _passwordValidator = passwordValidator;
        _breachEvaluator = breachEvaluator;
        _eventDispatcher = eventDispatcher;
        _accountLockout = accountLockout;
        _passwordSettings = passwordSettings.Value;
        _sessionSettings = sessionSettings.Value;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(ChangePasswordCommand request, CancellationToken cancellationToken)
    {
        // Get the user
        var user = await _userRepository.GetByIdAsync(request.UserId, cancellationToken);

        if (user == null)
        {
            return UserErrors.NotFound(request.UserId);
        }

        // External-only accounts have no password to change: nothing to guess, nothing to count.
        if (user.PasswordHash is null)
        {
            return UserErrors.InvalidCurrentPassword;
        }

        // The current password, through the door
        var accepted = await _passwordDoor.CheckCurrentPasswordAsync(
            user,
            new PasswordAttempt(
                user.Email.Value, request.CurrentPassword, request.IpAddress, request.UserAgent, request.DeviceId),
            cancellationToken);
        if (accepted.IsError)
        {
            _logger.LogWarning(
                "Password change refused for user {UserId}: {ErrorCode}",
                request.UserId,
                accepted.FirstError.Code);

            return accepted.Errors;
        }

        // The account as it is after the door: a lapsed lock was repaired and the row read again.
        user = accepted.Value.User;

        // Validate password strength
        var passwordValidation = _passwordValidator.Validate(request.NewPassword, nameof(request.NewPassword));
        if (passwordValidation.IsError)
        {
            return passwordValidation.Errors;
        }

        // Breached-password policy (no-op when disabled; may warn-and-allow or reject)
        var breachResult = await _breachEvaluator.EvaluateAsync(request.NewPassword, cancellationToken);
        if (breachResult.IsError)
        {
            return breachResult.Errors;
        }

        // Check password history to prevent reuse
        var recentHashes = await _passwordHistoryRepository.GetRecentHashesAsync(
            request.UserId,
            _passwordSettings.HistoryCount,
            cancellationToken);

        foreach (var historicalHash in recentHashes)
        {
            if (_passwordHasher.VerifyPassword(request.NewPassword, historicalHash))
            {
                _logger.LogWarning(
                    "Password change rejected for user {UserId}: password recently used",
                    request.UserId);

                return UserErrors.PasswordRecentlyUsed;
            }
        }

        // Also check against current password
        if (_passwordHasher.VerifyPassword(request.NewPassword, accepted.Value.VerifiedHash))
        {
            return UserErrors.PasswordRecentlyUsed;
        }

        // Hash the new password
        var newPasswordHash = _passwordHasher.HashPassword(request.NewPassword);

        // Update the password. S20 (D-T19 D): the passkeys registered in the 72 hours before
        // the change go once it has committed — a phishing proxy holding a two-factor
        // session could have planted one — and the older ones stay, listed in the notice.
        // Cut once, now.
        var passkeyCutoff = _recentPasskeys.CutoffNow();

        // From the write on, no step takes the request's token (REVIEW 150 F1, F2; REVIEW-FIXES
        // 150 F14): a client that disconnects must not leave the password changed and the rest
        // undone — the sessions, the passkeys, the notice, the lock.
        //
        // The password, the end of the other sessions and the end of the other browsers' single
        // sign-on are one transaction (OI-114): if any of it fails, none of it happened, and the
        // person tries again with the password they have.
        var shouldTerminateSessions = request.TerminateSessions
            ?? _sessionSettings.TerminateSessionsOnPasswordChange;

        var changed = await _userRepository.ChangePasswordAsync(
            user,
            newPasswordHash,
            shouldTerminateSessions
                ? new SessionEnding(
                    request.CurrentSessionId,
                    EndReason,
                    IdpSessionCandidates.ToSpare(_credentialHasher, request.IdpSessionToken))
                : null,
            CancellationToken.None);
        if (changed.IsError)
        {
            _logger.LogWarning(
                "Password change for user {UserId} found the password changed under it; nothing was written",
                request.UserId);
            return changed.Errors;
        }

        // The change is made. Every step from here on stands alone (AfterCommit): one that fails is
        // logged, the ones after it still run, and the answer says what happened.
        await AfterCommit.RunAsync(_logger, request.UserId, "revoke the tokens of the ended sessions", () =>
            RevokeEndedSessionsAsync(request, shouldTerminateSessions, changed.Value));

        // The other sessions have ended, so a passkey registration in flight from one of them either
        // committed already, and this revocation catches it, or finds its session ended
        // and stores nothing.
        var recentRevoked = await AfterCommit.RunAsync(
            _logger,
            request.UserId,
            "revoke the recent passkeys",
            () => _recentPasskeys.RevokeRecentAsync(
                user, passkeyCutoff, PasskeyRemovalReasons.PasswordChange, request.UserId),
            whenItFails: 0);

        // Write, then read, on both sides (REVIEW 151 F2): a passkey sign-in in flight with one
        // of those passkeys writes its session, then reads the passkey again. One whose session
        // was written after the sweep above is ended by this second one; a later one finds the
        // passkey revoked and ends its own.
        if (recentRevoked > 0 && shouldTerminateSessions)
        {
            await AfterCommit.RunAsync(_logger, request.UserId, "end the sessions of the revoked passkeys", () =>
                RevokeOtherCredentialsAsync(request));
        }

        // The entity raises PasswordChangedEvent with the passkeys still live now, read after
        // the revocation: a failed one leaves the recent passkeys listed, never hidden. If they
        // cannot be read, the notice goes without them, and says nothing of passkeys.
        IReadOnlyList<PasskeySummary> unread = [];
        var passkeysThatStay = await AfterCommit.RunAsync(
            _logger,
            request.UserId,
            "read the passkeys the notice lists",
            () => _recentPasskeys.StillLiveAsync(request.UserId, CancellationToken.None),
            whenItFails: unread);
        user.ChangePassword(newPasswordHash, request.UserId, passkeysThatStay);

        // The current password was just proved, and replaced: a lock raised by
        // strangers' wrong passwords is lifted and the count starts again (owner
        // decision G8). An administrator's lock is left as it is.
        await AfterCommit.RunAsync(_logger, request.UserId, "lift the automatic lock", () =>
            _accountLockout.ClearAutomaticLockAsync(request.UserId, CancellationToken.None));

        // Cleanup old password history entries beyond the limit
        await AfterCommit.RunAsync(_logger, request.UserId, "clean up the password history", () =>
            _passwordHistoryRepository.CleanupOldHistoryAsync(
                request.UserId,
                _passwordSettings.HistoryCount,
                CancellationToken.None));

        await AfterCommit.RunAsync(_logger, request.UserId, "record the change and tell the person", () =>
            _eventDispatcher.DispatchEventsAsync(user, CancellationToken.None));

        return Result.Success;
    }

    /// <summary>
    /// What follows the end of the account's other sessions when the change asked for it: their tokens.
    /// </summary>
    private async Task RevokeEndedSessionsAsync(
        ChangePasswordCommand request, bool terminateSessions, IReadOnlyList<UserSession> ended)
    {
        if (!terminateSessions)
        {
            _logger.LogInformation(
                "Password changed for user {UserId}, sessions preserved per request/configuration",
                request.UserId);
            return;
        }

        await _credentialRevocation.RevokeCredentialsAfterEndingAsync(
            request.UserId,
            ended,
            request.CurrentSessionId,
            request.IdpSessionToken,
            revokedBy: request.UserId,
            EndReason);

        _logger.LogInformation(
            request.CurrentSessionId.HasValue
                ? "Password changed for user {UserId}, revoked other credentials (current session preserved)"
                : "Password changed for user {UserId}, revoked all credentials",
            request.UserId);
    }

    /// <summary>
    /// Every credential of the account but the caller's own session and browser, once more.
    /// </summary>
    /// <remarks>
    /// Through the revocation service, never the session repository alone: ending a
    /// UserSessions row stops its refreshes, and the service is what also revokes the refresh
    /// tokens, blacklists the session ids so already-issued access tokens die now, and revokes
    /// the SSO sessions.
    /// </remarks>
    private Task<int> RevokeOtherCredentialsAsync(ChangePasswordCommand request) =>
        _credentialRevocation.RevokeCredentialsAsync(
            request.UserId,
            request.CurrentSessionId,
            request.IdpSessionToken,
            revokedBy: request.UserId,
            EndReason,
            CancellationToken.None);
}
