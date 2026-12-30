using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.AccountDeletion.Common;

/// <summary>
/// Issues and verifies deletion re-authentication OTPs — the single factor
/// behind both the in-app flow and the public no-login flow. Mirrors the email
/// verification semantics: a 6-digit code stored as a keyed hash, short expiry,
/// capped attempts for each code and each day, issuance rate limiting. Every
/// verification failure shape maps to the single generic InvalidOtp error
/// (anti-enumeration).
/// </summary>
public class DeletionOtpService
{
    private readonly IAccountDeletionVerificationRepository _verificationRepository;
    private readonly INotificationService _notificationService;
    private readonly IOtpGenerator _otpGenerator;
    private readonly IOtpHasher _otpHasher;
    private readonly AccountDeletionSettings _settings;
    private readonly EmailSettings _emailSettings;
    private readonly IEnvironmentInfo _environment;
    private readonly ILogger<DeletionOtpService> _logger;

    public DeletionOtpService(
        IAccountDeletionVerificationRepository verificationRepository,
        INotificationService notificationService,
        IOtpGenerator otpGenerator,
        IOtpHasher otpHasher,
        IOptionsSnapshot<AccountDeletionSettings> settings,
        IOptionsSnapshot<EmailSettings> emailSettings,
        IEnvironmentInfo environment,
        ILogger<DeletionOtpService> logger)
    {
        _verificationRepository = verificationRepository;
        _notificationService = notificationService;
        _otpGenerator = otpGenerator;
        _otpHasher = otpHasher;
        _settings = settings.Value;
        _emailSettings = emailSettings.Value;
        _environment = environment;
        _logger = logger;
    }

    /// <summary>
    /// Generates, stores and emails a deletion verification code for the user. An account has one live code at a time.
    /// </summary>
    /// <param name="user">The account.</param>
    /// <param name="signedIn">
    /// Whether the account itself asks, signed in: its request puts a new code in the place of the live one. Where
    /// nobody is signed in, a request that finds a live code makes nothing, mails nothing and answers the same: that
    /// code is in the owner's inbox, and asking again does not end it.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<ErrorOr<Success>> IssueAsync(User user, bool signedIn, CancellationToken cancellationToken)
    {
        var recentCount = await _verificationRepository.GetRecentCountAsync(
            user.Id, _emailSettings.RateLimitWindow, cancellationToken);
        if (recentCount >= _emailSettings.MaxOtpRequestsPerWindow)
        {
            _logger.LogWarning(
                "Rate limit exceeded for deletion verification: {Email}", EmailMasking.Mask(user.Email));
            return AccountDeletionErrors.TooManyRequests;
        }

        if (signedIn)
        {
            await _verificationRepository.InvalidateAllForUserAsync(user.Id, cancellationToken);
        }

        // The store decides and writes in one step, so requests that arrive together make one code.
        var otp = _otpGenerator.GenerateNumericOtp(6);
        var verification = AccountDeletionVerification.Create(
            user.Id, user.Email, _otpHasher.Hash(user.Id.ToString(), otp), _settings.EffectiveOtpExpirationMinutes);
        if (!await _verificationRepository.TryCreateAsync(verification, cancellationToken))
        {
            _logger.LogInformation(
                "Deletion code requested for user {UserId} while a live code exists; not reissued", user.Id);
            return Result.Success;
        }

        // With email disabled the log is the only other place the code exists,
        // which is what makes the flow testable locally. Gated on the environment
        // as well as the setting: this code IS the credential - it is the single
        // factor behind an irreversible deletion, and issuance is reachable
        // anonymously through the public wizard, so anyone who knows an address
        // can make this line fire. Email:Enabled is a hot setting an operator can
        // flip from the console in production, so on its own it would put a live
        // deletion code in the production log. Note the code is not masked the way
        // the address beside it is.
        if (!_emailSettings.Enabled && _environment.IsDevelopment)
        {
            _logger.LogWarning(
                "Email disabled - deletion OTP for {Email}: {Otp} (expires in {Minutes} minutes)",
                EmailMasking.Mask(user.Email), otp, _settings.EffectiveOtpExpirationMinutes);
        }

        var recipientName = AccountDeletionRequestor.DisplayNameOf(user);
        var sendResult = await _notificationService.SendOrEndAsync(
            new NotificationRequest
            {
                TypeCode = NotificationTypeCodes.AccountDeletionVerification,
                RecipientAddress = user.Email,
                RecipientName = recipientName,
                RecipientUserId = user.Id,
                Variables = new Dictionary<string, object?>
                {
                    ["UserName"] = recipientName,
                    ["OtpCode"] = otp,
                    ["ExpirationMinutes"] = _settings.EffectiveOtpExpirationMinutes
                }
            },
            _logger,
            token => _verificationRepository.InvalidateAllForUserAsync(user.Id, token),
            cancellationToken);

        if (sendResult.IsError)
        {
            _logger.LogError(
                "Failed to send deletion verification email to {UserId}: {Error}",
                user.Id, sendResult.FirstError.Description);
            return EmailVerificationErrors.EmailSendFailed;
        }

        return Result.Success;
    }

    /// <summary>
    /// Verifies a deletion code and uses it. A wrong, expired, used or replaced code, one out of attempts, and an
    /// account whose day is full are one generic error; the log names the reason and the account.
    /// </summary>
    /// <remarks>
    /// The wrong codes of an account count for 24 hours, wherever they were entered. The public page stops at the
    /// day's number and the app at twice that number, over the same count: nothing entered at the page can use up the
    /// app's part, and a session alone cannot try codes without end.
    /// </remarks>
    /// <param name="user">The account the code has to belong to.</param>
    /// <param name="otpCode">The code as it was typed.</param>
    /// <param name="signedIn">Whether the account itself is signed in (the app), or nobody is (the public page).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<ErrorOr<Success>> VerifyAsync(
        User user, string otpCode, bool signedIn, CancellationToken cancellationToken)
    {
        if (await _verificationRepository.GetLiveAsync(user.Id, cancellationToken) is not { } live)
        {
            return Refused(user, "no live code");
        }

        // Count the attempt before the code is compared: a wrong code stays counted, the use of a right one gives it back.
        var perDay = _emailSettings.EffectiveMaxWrongCodesPerDay;
        var attempt = await _verificationRepository.TryReserveAttemptAsync(
            live, signedIn ? 2 * perDay : perDay, cancellationToken);
        if (attempt.IsError)
        {
            return Refused(user, attempt.FirstError.Code);
        }

        if (!_otpHasher.Verify(user.Id.ToString(), otpCode, live.OtpHash))
        {
            return Refused(user, "wrong code");
        }

        // Of two right codes arriving together, only the one that uses the row goes on.
        if (!await _verificationRepository.TryConsumeAsync(live.Id, cancellationToken))
        {
            return Refused(user, "code used or replaced");
        }

        return Result.Success;
    }

    /// <summary>One answer for every refusal; the line in the log is where they differ.</summary>
    private Error Refused(User user, string reason)
    {
        _logger.LogWarning("Deletion code for user {UserId} refused: {Reason}", user.Id, reason);
        return AccountDeletionErrors.InvalidOtp;
    }
}
