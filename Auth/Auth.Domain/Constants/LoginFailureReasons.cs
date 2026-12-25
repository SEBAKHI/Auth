namespace Auth.Domain.Constants;

/// <summary>
/// The prose written to <c>LoginAttempts.FailureReason</c> by the sign-in
/// handlers. Named here because three readers depend on the exact text: the
/// per-address lockout ceiling counts only <see cref="InvalidPassword"/> rows,
/// the dashboard's locked-out metric matches <see cref="AccountLocked"/>, and
/// the end of a held sign-in settles only a <see cref="PasswordChangeRequired"/>
/// row. A retyped literal in any of them would silently zero a control, or leave
/// a completed sign-in listed as a failed one.
/// </summary>
public static class LoginFailureReasons
{
    /// <summary>A password was presented and did not verify.</summary>
    public const string InvalidPassword = "Invalid password";

    /// <summary>Refused because the account was locked at the time.</summary>
    public const string AccountLocked = "Account locked";

    /// <summary>
    /// Refused because this client address had already spent its own allowance
    /// of wrong passwords against this account. Recorded for the audit trail;
    /// deliberately not counted toward the ceiling it reports.
    /// </summary>
    public const string SourceLocked = "Source locked";

    /// <summary>
    /// Held because the account owes a new password (OI-318): no session until the
    /// person chooses one. The one reason a later request may replace: the row is
    /// settled when that sign-in ends.
    /// </summary>
    public const string PasswordChangeRequired = "Password change required";
}
