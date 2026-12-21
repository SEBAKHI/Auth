using Auth.Application.Interfaces;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Passkeys.Common;
using Auth.Application.Validators;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Errors;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Authentication.ResetPassword;

/// <summary>
/// Handler for the reset password command.
/// </summary>
public class ResetPasswordCommandHandler : IRequestHandler<ResetPasswordCommand, ErrorOr<Success>>
{
    private readonly IUserRepository _userRepository;
    private readonly IPasswordResetTokenRepository _passwordResetTokenRepository;
    private readonly IPasswordHistoryRepository _passwordHistoryRepository;
    private readonly ICredentialRevocationService _credentialRevocation;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ICredentialHasher _credentialHasher;
    private readonly PasswordValidator _passwordValidator;
    private readonly IPasswordBreachEvaluator _breachEvaluator;
    private readonly PasswordSettings _passwordSettings;
    private readonly SessionSettings _sessionSettings;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly IAccountLockout _accountLockout;
    private readonly ITwoFactorStateStore _twoFactorStateStore;
    private readonly ITwoFactorChallengeRepository _twoFactorChallengeRepository;
    private readonly RecentPasskeyRevocation _recentPasskeys;
    private readonly ILogger<ResetPasswordCommandHandler> _logger;

    public ResetPasswordCommandHandler(
        IUserRepository userRepository,
        IPasswordResetTokenRepository passwordResetTokenRepository,
        IPasswordHistoryRepository passwordHistoryRepository,
        ICredentialRevocationService credentialRevocation,
        IPasswordHasher passwordHasher,
        ICredentialHasher credentialHasher,
        PasswordValidator passwordValidator,
        IPasswordBreachEvaluator breachEvaluator,
        IOptionsSnapshot<PasswordSettings> passwordSettings,
        IOptionsSnapshot<SessionSettings> sessionSettings,
        IDomainEventDispatcher eventDispatcher,
        IAccountLockout accountLockout,
        ITwoFactorStateStore twoFactorStateStore,
        ITwoFactorChallengeRepository twoFactorChallengeRepository,
        RecentPasskeyRevocation recentPasskeys,
        ILogger<ResetPasswordCommandHandler> logger)
    {
        _recentPasskeys = recentPasskeys;
        _userRepository = userRepository;
        _passwordResetTokenRepository = passwordResetTokenRepository;
        _passwordHistoryRepository = passwordHistoryRepository;
        _credentialRevocation = credentialRevocation;
        _passwordHasher = passwordHasher;
        _credentialHasher = credentialHasher;
        _passwordValidator = passwordValidator;
        _breachEvaluator = breachEvaluator;
        _passwordSettings = passwordSettings.Value;
        _sessionSettings = sessionSettings.Value;
        _eventDispatcher = eventDispatcher;
        _accountLockout = accountLockout;
        _twoFactorStateStore = twoFactorStateStore;
        _twoFactorChallengeRepository = twoFactorChallengeRepository;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(ResetPasswordCommand request, CancellationToken cancellationToken)
    {
        // The token identifies the user on its own: it is fingerprinted deterministically,
        // so what was submitted is looked up directly, under every key it may have been
        // stored with. The query also filters out used and expired tokens.
        var candidates = _credentialHasher.Candidates(CredentialPurpose.PasswordReset, request.Token);
        var resetToken = await _passwordResetTokenRepository.GetByTokenHashAsync(candidates, cancellationToken);

        if (resetToken == null)
        {
            _logger.LogWarning("Invalid, used or expired password reset token submitted");
            return PasswordResetErrors.InvalidOrExpiredToken;
        }

        var user = await _userRepository.GetByIdAsync(resetToken.UserId, cancellationToken);

        if (user == null)
        {
            _logger.LogWarning(
                "Password reset token {TokenId} resolved to a missing user {UserId}",
                resetToken.Id, resetToken.UserId);
            return PasswordResetErrors.InvalidOrExpiredToken;
        }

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
            user.Id,
            _passwordSettings.HistoryCount,
            cancellationToken);

        foreach (var historicalHash in recentHashes)
        {
            if (_passwordHasher.VerifyPassword(request.NewPassword, historicalHash))
            {
                _logger.LogWarning(
                    "Password reset rejected for user {UserId}: password recently used",
                    user.Id);
                return UserErrors.PasswordRecentlyUsed;
            }
        }

        // Also check against the current password — absent when an
        // external-only account uses the reset link to set its first one.
        if (user.PasswordHash is not null
            && _passwordHasher.VerifyPassword(request.NewPassword, user.PasswordHash))
        {
            return UserErrors.PasswordRecentlyUsed;
        }

        // Hash the new password
        var newPasswordHash = _passwordHasher.HashPassword(request.NewPassword);

        // Which event this is, decided from the account as it was read, BEFORE the write. An
        // external-only account (Google, Apple) has no hash, so this reset is the first
        // credential it has ever had - a different security event from a rotation. Until now
        // this handler mutated nothing and dispatched nothing, so a reset left no audit trail
        // at all. S20 (D-T19 D): the passkeys registered in the 72 hours before this reset go
        // once it has committed; the older ones stay, and the notice lists them. Cut once, now.
        var settingFirstPassword = user.PasswordHash is null;
        var passkeyCutoff = _recentPasskeys.CutoffNow();

        // The link is spent first, right after the last check that can refuse and before the
        // first write (REVIEW-FIXES 150 F14, OI-31): the statement is conditional and its row
        // count is read, so of two submissions of one link only one goes on, and the other
        // writes nothing. From the spend on, no step takes the request's token: the link is
        // gone, so a reset a client stopped halfway would leave the account half taken back,
        // with no link left to finish it.
        if (!await _passwordResetTokenRepository.MarkAsUsedAsync(resetToken.Id, CancellationToken.None))
        {
            _logger.LogWarning(
                "Password reset token {TokenId} was spent by another submission; nothing was written",
                resetToken.Id);
            return PasswordResetErrors.InvalidOrExpiredToken;
        }

        // Add current password to history
        if (user.PasswordHash is not null)
        {
            var passwordHistory = new PasswordHistory(
                Guid.NewGuid(),
                user.Id,
                user.PasswordHash,
                DateTime.UtcNow);

            await _passwordHistoryRepository.AddAsync(passwordHistory, CancellationToken.None);
        }

        // Update the password
        await _userRepository.UpdatePasswordAsync(
            user.Id,
            newPasswordHash,
            user.Id,
            CancellationToken.None);

        // What takes the account back: the sessions first, so a passkey registration in flight
        // from one of them either committed already, and the revocation below catches it, or
        // finds its session ended and stores nothing (REVIEW 150 F1, F2). The passkeys then go
        // even when ending the sessions throws, whose exception surfaces after it (F14).
        var shouldTerminateSessions = request.TerminateSessions
            ?? _sessionSettings.TerminateSessionsOnPasswordReset;

        var recentRevoked = 0;
        try
        {
            await EndSessionsAsync(user.Id, shouldTerminateSessions);
        }
        finally
        {
            // S20 (D-T19 D): a passkey registered in the 72 hours before the reset may be the
            // door of whoever held the account; it goes now, never failing the reset.
            recentRevoked = await _recentPasskeys.RevokeRecentAsync(user, passkeyCutoff, PasskeyRemovalReasons.PasswordReset, user.Id);
        }

        // Write, then read, on both sides (REVIEW 151 F2): a passkey sign-in in flight with one
        // of those passkeys writes its session, then reads the passkey again. One whose session
        // was written after the sweep above is ended by this second one; a later one finds the
        // passkey revoked and ends its own.
        if (recentRevoked > 0)
        {
            await SweepSessionsAsync(user.Id, shouldTerminateSessions);
        }

        // The entity raises its event with the passkeys still live now, read after the
        // revocation: a failed one leaves the recent passkeys listed, never hidden. It cannot
        // refuse here: a first password is refused only on an account that has one, which
        // settingFirstPassword, decided from the same read, excludes.
        var passkeysThatStay = await _recentPasskeys.StillLiveAsync(user.Id, CancellationToken.None);
        if (settingFirstPassword)
        {
            var initialPassword = user.SetInitialPassword(newPasswordHash, user.Id, passkeysThatStay);
            if (initialPassword.IsError)
            {
                return initialPassword.Errors;
            }
        }
        else
        {
            user.ChangePassword(newPasswordHash, user.Id, passkeysThatStay);
        }

        // A completed reset replaces the password the strangers were guessing, so
        // a lock raised by their wrong passwords has nothing left to protect: it is
        // lifted, timed or hard, and the count starts again. The statement decides
        // from the row, unconditionally: an administrator's lock (count 0) is an
        // incident-response decision a self-service reset must never undo, and it
        // is left as it is, like Inactive and Pending and the second factor's own
        // counter. The link is already spent (F14): should this fail, the way out
        // is a new link, which a lock raised by guessing does not stop.
        await _accountLockout.ClearAutomaticLockAsync(user.Id, CancellationToken.None);

        // Invalidate on use, not on request: any other live link for this
        // account (issued before the one-live-link rule shipped, or still in
        // an inbox) dies now that the password has changed.
        await _passwordResetTokenRepository.InvalidateAllForUserAsync(user.Id, CancellationToken.None);

        // Cleanup old password history
        await _passwordHistoryRepository.CleanupOldHistoryAsync(
            user.Id,
            _passwordSettings.HistoryCount,
            CancellationToken.None);

        // And the emailed second factor's count and lock (S24, LK4 (c)): the reset
        // proved the same mailbox the code goes to, so it is that factor's way out
        // of its hard lock. The authenticator app's count is not a reset's to clear.
        // With them (OI-220 (3), (5)): every open challenge of the account ends, of
        // every purpose — an enrollment or a switch-off begun before the reset is not
        // finished after it — and the emailed codes already sent stop counting
        // against the send caps, which the holder of the mailbox just proved. Only
        // a completed reset gives the budget back: a changed password, a new sign-in
        // or an ended challenge never does.
        // After the link is spent and the sessions are settled, never allowed to fail
        // the reset, and never stopped by a client that disconnects: the password is
        // already changed (CancellationToken.None, as for the session revocation).
        // The challenges end first and on their own: a failure of the other two (the
        // API running before the schema it reads, say) must not leave
        // an enrollment or a switch-off open. A failure of those two leaves the lock
        // and the caps as they were, the safe side, and nothing else undone.
        try
        {
            await _twoFactorChallengeRepository.InvalidateEveryPurposeForUserAsync(user.Id, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "Password reset for user {UserId} completed, but its open second-factor challenges could not be ended",
                user.Id);
        }

        try
        {
            await _twoFactorStateStore.ClearEmailCodeLockAsync(user.Id, CancellationToken.None);
            await _twoFactorChallengeRepository.RestoreEmailCodeSendBudgetAsync(user.Id, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "Password reset for user {UserId} completed, but the emailed second factor's lock or send caps could not be cleared; they stay as they were",
                user.Id);
        }

        // The link went to the account's own address and nowhere else, whoever asked for it, so
        // whoever spent it holds that mailbox: the address is confirmed, and the new password is
        // not followed by one more code to the mailbox it was just set from. Like the steps above,
        // after the password and the sessions and never allowed to fail the reset: a failure costs
        // that one code. Confirmed any earlier, a password write that then failed would leave the
        // old password on an address it could now sign in to.
        try
        {
            await AuthenticationHelper.ConfirmAddressAsync(
                _userRepository, user, "a password reset link", _logger, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "Password reset for user {UserId} completed, but the address could not be confirmed; the next sign-in asks for a code",
                user.Id);
        }

        // Dispatched last, mirroring ChangePasswordCommandHandler: the password is persisted
        // and the sessions are settled before anything reacts to the event.
        await _eventDispatcher.DispatchEventsAsync(user, CancellationToken.None);

        return Result.Success;
    }

    /// <summary>
    /// Ends what the reset must end, with no token a client can cancel: every credential, or,
    /// when the application sessions are kept, the SSO sessions alone.
    /// </summary>
    private async Task EndSessionsAsync(Guid userId, bool terminateSessions)
    {
        var ended = await SweepSessionsAsync(userId, terminateSessions);

        if (terminateSessions)
        {
            _logger.LogInformation(
                "Password reset for user {UserId}, revoked all credentials",
                userId);
            return;
        }

        _logger.LogInformation(
            "Password reset for user {UserId}, application sessions preserved per request/configuration; revoked {IdpSessionCount} SSO sessions",
            userId, ended);
    }

    /// <summary>
    /// The sweep itself: every credential, or the SSO sessions alone; how many ended.
    /// </summary>
    /// <remarks>
    /// The full wipe, not a session-row termination. Ending the rows alone evicts nobody:
    /// nothing on the refresh path consults the session, so an unrevoked refresh token mints
    /// a fresh access token and the reset locks nothing out. It also revokes the SSO
    /// sessions. Preserving application sessions is a usability choice the operator may
    /// make. Preserving single sign-on is not: this is the action someone takes when they
    /// believe they have been compromised, and an SSO cookie that predates the reset still
    /// mints authorization codes for every application the account can enter. So it goes
    /// regardless of the flag, and no caller can opt out.
    /// </remarks>
    private Task<int> SweepSessionsAsync(Guid userId, bool terminateSessions) =>
        terminateSessions
            ? _credentialRevocation.RevokeAllCredentialsAsync(
                userId,
                revokedBy: userId,
                "Password reset",
                CancellationToken.None)
            : _credentialRevocation.RevokeIdpSessionsAsync(
                userId,
                exceptIdpSessionToken: null,
                CancellationToken.None);
}
