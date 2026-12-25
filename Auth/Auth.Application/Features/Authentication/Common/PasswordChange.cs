using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Features.Passkeys.Common;
using Auth.Application.Interfaces;
using Auth.Application.Validators;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using ErrorOr;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Authentication.Common;

/// <summary>
/// The new password of an account that has one, and what the change may keep.
/// </summary>
/// <param name="CurrentHash">The hash the account has now: the new password must not be the same one.</param>
/// <param name="NewPassword">The new password as typed.</param>
/// <param name="TerminateSessions">
/// Whether the account's sessions end with the change. Null means the server's configured default.
/// </param>
/// <param name="CurrentSessionId">The session that stays, if there is one.</param>
/// <param name="IdpSessionToken">The single sign-on of the browser that stays, if there is one.</param>
public sealed record RequestedPasswordChange(
    string CurrentHash,
    string NewPassword,
    bool? TerminateSessions = null,
    Guid? CurrentSessionId = null,
    string? IdpSessionToken = null)
{
    // It carries a password and a hash; the synthesized ToString would print both into any log
    // line or assertion message it reaches.
    public override string ToString() => $"RequestedPasswordChange {{ TerminateSessions = {TerminateSessions} }}";
}

/// <summary>
/// The change of a password, once its caller has settled who is asking: the policy, the breach check and
/// the history, the write, and everything that follows it. A signed-in person changing their password and
/// a sign-in held for a new one share it (OI-318), so both keep the same rules and leave the same behind.
/// </summary>
/// <remarks>
/// A password it refuses writes nothing. <see cref="UserErrors.InvalidCurrentPassword"/> is the write's own
/// refusal, never a rule's: the password was replaced since the caller read the account.
/// </remarks>
public sealed class PasswordChange
{
    private const string EndReason = "Password changed";

    private readonly IUserRepository _userRepository;
    private readonly IPasswordHistoryRepository _passwordHistoryRepository;
    private readonly ICredentialRevocationService _credentialRevocation;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ICredentialHasher _credentialHasher;
    private readonly PasswordValidator _passwordValidator;
    private readonly IPasswordBreachEvaluator _breachEvaluator;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly IAccountLockout _accountLockout;
    private readonly PasswordSettings _passwordSettings;
    private readonly SessionSettings _sessionSettings;
    private readonly RecentPasskeyRevocation _recentPasskeys;

    public PasswordChange(
        IUserRepository userRepository,
        IPasswordHistoryRepository passwordHistoryRepository,
        ICredentialRevocationService credentialRevocation,
        IPasswordHasher passwordHasher,
        ICredentialHasher credentialHasher,
        PasswordValidator passwordValidator,
        IPasswordBreachEvaluator breachEvaluator,
        IDomainEventDispatcher eventDispatcher,
        IAccountLockout accountLockout,
        IOptionsSnapshot<PasswordSettings> passwordSettings,
        IOptionsSnapshot<SessionSettings> sessionSettings,
        RecentPasskeyRevocation recentPasskeys)
    {
        _recentPasskeys = recentPasskeys;
        _userRepository = userRepository;
        _passwordHistoryRepository = passwordHistoryRepository;
        _credentialRevocation = credentialRevocation;
        _passwordHasher = passwordHasher;
        _credentialHasher = credentialHasher;
        _passwordValidator = passwordValidator;
        _breachEvaluator = breachEvaluator;
        _eventDispatcher = eventDispatcher;
        _accountLockout = accountLockout;
        _passwordSettings = passwordSettings.Value;
        _sessionSettings = sessionSettings.Value;
    }

    /// <summary>Makes the change, or says which rule refused it.</summary>
    /// <param name="user">The account, as the caller read it with the proof that lets it change its password.</param>
    /// <param name="request">The new password, and what stays.</param>
    /// <param name="logger">The caller's own log: the lines name the act that asked for the change.</param>
    /// <param name="cancellationToken">Looked at until the write, and never after it.</param>
    public async Task<ErrorOr<Success>> MakeAsync(
        User user, RequestedPasswordChange request, ILogger logger, CancellationToken cancellationToken)
    {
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
                logger.LogWarning(
                    "Password change rejected for user {UserId}: password recently used",
                    user.Id);

                return UserErrors.PasswordRecentlyUsed;
            }
        }

        // Also check against current password
        if (_passwordHasher.VerifyPassword(request.NewPassword, request.CurrentHash))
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
            logger.LogWarning(
                "Password change for user {UserId} found the password changed under it; nothing was written",
                user.Id);
            return changed.Errors;
        }

        // The change is made. Every step from here on stands alone (AfterCommit): one that fails is
        // logged, the ones after it still run, and the answer says what happened.
        await AfterCommit.RunAsync(logger, user.Id, "revoke the tokens of the ended sessions", () =>
            RevokeEndedSessionsAsync(user.Id, request, shouldTerminateSessions, changed.Value, logger));

        // The other sessions have ended, so a passkey registration in flight from one of them either
        // committed already, and this revocation catches it, or finds its session ended
        // and stores nothing.
        var recentRevoked = await AfterCommit.RunAsync(
            logger,
            user.Id,
            "revoke the recent passkeys",
            () => _recentPasskeys.RevokeRecentAsync(
                user, passkeyCutoff, PasskeyRemovalReasons.PasswordChange, user.Id),
            whenItFails: 0);

        // Write, then read, on both sides (REVIEW 151 F2): a passkey sign-in in flight with one
        // of those passkeys writes its session, then reads the passkey again. One whose session
        // was written after the sweep above is ended by this second one; a later one finds the
        // passkey revoked and ends its own.
        if (recentRevoked > 0 && shouldTerminateSessions)
        {
            await AfterCommit.RunAsync(logger, user.Id, "end the sessions of the revoked passkeys", () =>
                RevokeOtherCredentialsAsync(user.Id, request));
        }

        // The entity raises PasswordChangedEvent with the passkeys still live now, read after
        // the revocation: a failed one leaves the recent passkeys listed, never hidden. If they
        // cannot be read, the notice goes without them, and says nothing of passkeys.
        IReadOnlyList<PasskeySummary> unread = [];
        var passkeysThatStay = await AfterCommit.RunAsync(
            logger,
            user.Id,
            "read the passkeys the notice lists",
            () => _recentPasskeys.StillLiveAsync(user.Id, CancellationToken.None),
            whenItFails: unread);
        user.ChangePassword(newPasswordHash, user.Id, passkeysThatStay);

        // The caller proved the account, and the password was just replaced: a lock
        // raised by strangers' wrong passwords is lifted and the count starts again
        // (decision G8). An administrator's lock is left as it is.
        await AfterCommit.RunAsync(logger, user.Id, "lift the automatic lock", () =>
            _accountLockout.ClearAutomaticLockAsync(user.Id, CancellationToken.None));

        // Cleanup old password history entries beyond the limit
        await AfterCommit.RunAsync(logger, user.Id, "clean up the password history", () =>
            _passwordHistoryRepository.CleanupOldHistoryAsync(
                user.Id,
                _passwordSettings.HistoryCount,
                CancellationToken.None));

        await AfterCommit.RunAsync(logger, user.Id, "record the change and tell the person", () =>
            _eventDispatcher.DispatchEventsAsync(user, CancellationToken.None));

        return Result.Success;
    }

    /// <summary>
    /// What follows the end of the account's other sessions when the change asked for it: their tokens.
    /// </summary>
    private async Task RevokeEndedSessionsAsync(
        Guid userId, RequestedPasswordChange request, bool terminateSessions, IReadOnlyList<UserSession> ended, ILogger logger)
    {
        if (!terminateSessions)
        {
            logger.LogInformation(
                "Password changed for user {UserId}, sessions preserved per request/configuration",
                userId);
            return;
        }

        await _credentialRevocation.RevokeCredentialsAfterEndingAsync(
            userId,
            ended,
            request.CurrentSessionId,
            request.IdpSessionToken,
            revokedBy: userId,
            EndReason);

        logger.LogInformation(
            request.CurrentSessionId.HasValue
                ? "Password changed for user {UserId}, revoked other credentials (current session preserved)"
                : "Password changed for user {UserId}, revoked all credentials",
            userId);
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
    private Task<int> RevokeOtherCredentialsAsync(Guid userId, RequestedPasswordChange request) =>
        _credentialRevocation.RevokeCredentialsAsync(
            userId,
            request.CurrentSessionId,
            request.IdpSessionToken,
            revokedBy: userId,
            EndReason,
            CancellationToken.None);
}
