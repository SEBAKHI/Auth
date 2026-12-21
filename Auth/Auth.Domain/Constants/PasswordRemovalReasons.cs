namespace Auth.Domain.Constants;

/// <summary>
/// Why an account's password was removed (OI-215): the <c>Reason</c> of
/// <see cref="Events.PasswordRemovedEvent"/>, recorded in the audit row and worded by
/// the notice. Declared once and never localized.
/// </summary>
public static class PasswordRemovalReasons
{
    /// <summary>
    /// The owner removed it from the profile, after a sign-in that proved it (D-215-3).
    /// </summary>
    public const string Owner = "owner";
}
