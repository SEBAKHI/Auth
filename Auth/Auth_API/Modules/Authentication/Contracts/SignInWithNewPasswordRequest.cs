namespace Auth_API.Modules.Authentication.Contracts;

/// <summary>
/// The new password a sign-in was held for, presented with that sign-in's ticket to complete it (OI-318).
/// </summary>
public record SignInWithNewPasswordRequest
{
    /// <summary>The <c>passwordChangeTicket</c> the held sign-in answered with.</summary>
    public string Ticket { get; init; } = string.Empty;

    /// <summary>
    /// The new password. Length and complexity are the configured policy's business, as at a reset.
    /// </summary>
    public string NewPassword { get; init; } = string.Empty;

    /// <summary>The new password confirmation (must match NewPassword).</summary>
    public string ConfirmNewPassword { get; init; } = string.Empty;
}
