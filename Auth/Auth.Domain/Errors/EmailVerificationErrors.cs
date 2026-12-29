using ErrorOr;

namespace Auth.Domain.Errors;

/// <summary>
/// Domain errors related to email verification operations.
/// </summary>
public static class EmailVerificationErrors
{
    public static Error InvalidOrExpiredOtp => Error.Validation(
        code: "EmailVerification.InvalidOrExpiredOtp",
        description: "The verification code is invalid or has expired.");

    public static Error OtpAlreadyUsed => Error.Validation(
        code: "EmailVerification.OtpAlreadyUsed",
        description: "This verification code has already been used.");

    public static Error TooManyAttempts => Error.Validation(
        code: "EmailVerification.TooManyAttempts",
        description: "Too many verification attempts. Please request a new code.");

    /// <summary>
    /// The address reached its ceiling of wrong codes for 24 hours at a step that needs
    /// no sign-in (D-110-2): its codes are refused there until the 24 hours have passed.
    /// Sign-up, sign-in by code and recovery by code share one count; confirming an
    /// address has its own. The other ways in and "forgot password" stay open.
    /// </summary>
    public static Error WrongCodeLimitReached => Error.Validation(
        code: "EmailVerification.WrongCodeLimitReached",
        description: "Too many wrong codes were entered for this address in the last 24 hours. Sign in another way, reset your password with \"Forgot password\", or try again later.");

    public static Error TooManyRequests => Error.Validation(
        code: "EmailVerification.TooManyRequests",
        description: "Too many verification code requests. Please try again later.");

    public static Error EmailAlreadyVerified => Error.Validation(
        code: "EmailVerification.EmailAlreadyVerified",
        description: "This email address has already been verified.");

    public static Error NoActiveToken => Error.Validation(
        code: "EmailVerification.NoActiveToken",
        description: "No active verification code found. Please request a new code.");

    public static Error EmailSendFailed => Error.Failure(
        code: "EmailVerification.EmailSendFailed",
        description: "Failed to send verification email. Please try again later.");

    public static Error UserNotFound => Error.NotFound(
        code: "EmailVerification.UserNotFound",
        description: "User not found.");

    public static Error InvalidOtpFormat => Error.Validation(
        code: "EmailVerification.InvalidOtpFormat",
        description: "The verification code must be exactly 6 digits.");

    // Request-validation rules (ADR 0001): validators declare these with
    // WithErrorCode, and the validation behavior carries the offending property.

    public static readonly Error OtpRequired = Error.Validation(
        code: "EmailVerification.OtpRequired",
        description: "Verification code is required.");

    public static readonly Error TargetRequired = Error.Validation(
        code: "EmailVerification.TargetRequired",
        description: "Either a user ID or an email address is required.");
}
